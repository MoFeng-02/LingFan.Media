using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// 基于 Apple VideoToolbox 的视频解码器（<see cref="IVideoDecoder"/>）。
/// </summary>
/// <remarks>
/// <para><b>架构</b>：demuxer 经 <see cref="MediaPacket"/> 传入<b>压缩</b>样本（avcC/hvcC 长度前缀 NAL），
/// 解码器在 <see cref="Initialize"/> 用 SPS/PPS/VPS 构建 <c>CMVideoFormatDescription</c>，
/// 创建 <c>VTDecompressionSession</c>，逐包喂入解出 <c>CVPixelBuffer</c>。</para>
/// <para><b>零拷贝默认，CPU 兜底</b>：<c>EnableVideoToolboxZeroCopy</c> 默认开启——Metal 生产者
/// （<see cref="IGpuFrameProducer"/>，ApiType=Metal）预检通过时，CVPixelBuffer 经 CFRetain 钉扎解码池缓冲，
/// IOSurface 交生产者零拷贝导入为 MTLTexture；生产者缺失/预检未过/单帧导入失败均回落
/// <see cref="SoftwareFrameResource"/> 软拷贝（能力自报 + 行为判据，不假绿）。</para>
/// <para><b>同步解码</b>：不清算 <c>kVTDecodeFrame_EnableAsynchronousDecompression</c>，回调在
/// <c>VTDecompressionSessionDecodeFrame</c> 返回前同步触发（Apple 文档保证），故热路径返回
/// <see cref="ValueTask.FromResult{TResult}"/>，无伪异步。</para>
/// <para><b>仅 Apple 可用</b>：非 Apple 运行时 <see cref="Initialize"/> 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// <para><b>空亮度诊断</b>：显式启用诊断开关时，硬件解码与 GPU 零拷贝路径在交付前抽检亮度平面；
/// 发现亮度全零的空缓冲即丢弃该帧，并在当前会话内回落软件解码、从最近关键帧重放重建参考帧
/// （见 Fallback 分部）。正常 GPU 热路径不做 CPU 像素映射。</para>
/// <para><b>分部划分</b>：Session 分部管解码会话构建、排空与替换，Decode 分部管解码通路（喂入/同步回调），
/// FrameCopy 分部管零拷贝导入与软件帧拷贝，Reorder 分部管呈现序重排（VideoToolbox 按解码序回调，含 B 帧时帧 PTS 非单调），
/// Fallback 分部管空亮度帧防护与软件回落，Errors 分部管解码错误记录与重新抛出。本文件为契约入口与生命周期。</para>
/// </remarks>
[UnconditionalSuppressMessage("Trimming", "IL2050",
    Justification = "无 [ComImport]，使用原始 [LibraryImport] P/Invoke，不会被裁剪器移除。仅 Apple 运行时使用。")]
internal sealed unsafe partial class AppleVideoDecoder : IVideoDecoder
{
    private readonly AppleBackend _backend;
    private readonly ILogger<AppleVideoDecoder> _logger;

    private readonly Queue<MediaPacket> _pendingInput = new();
    private readonly Queue<VideoFrame> _pendingFrames = new();

    private VideoCodec _codecType = VideoCodec.Unknown;
    private VideoSettings _settings = null!;

    private nint _formatDescription;  // CMVideoFormatDescription（+1）
    private nint _session;            // VTDecompressionSession（+1）
    private GCHandle _gcHandle;       // 回调 refCon -> this

    // 零拷贝路径（初始化时判定一次；逐帧导入仍以 TryImport 行为判据兜底）
    private readonly IGpuFrameProducer? _gpuProducer;
    private bool _zeroCopyActive;
    private long _gpuFrames;          // 零拷贝出帧计数（诊断）
    private long _cpuFrames;          // 软拷贝出帧计数（诊断）

    // 同步解码：回调在 DecodeFrame 内触发，用实例字段传递当前帧时间戳（单管线线程，无并发）
    private TimeSpan _currentPts;
    private TimeSpan _currentDur;
    private bool _currentKey;

    // 解码失败状态：原生回调内不能抛托管异常，首个错误记录于此，由 DecodeAsync/FlushAsync 重新抛出。
    private ExceptionDispatchInfo? _decodeError;

    private bool _initialized;
    private bool _disposed;

    // 诊断档（环境变量门控，默认全关即常规解码路径）：
    // LINGFAN_APPLE_VT_ASYNC=1     异步解码标志 + 逐帧 WaitForAsynchronousFrames 排空（走会话异步内部路径）
    // LINGFAN_APPLE_VT_IDR_ONLY=1  仅喂关键帧（输出不连续属预期）
    // LINGFAN_APPLE_VT_NO_COPY=1   回调只计数不拷贝（不出帧属预期）
    // LINGFAN_APPLE_VT_READONLY=1  软拷贝锁定改只读锁（走不同 CV 内部路径）
    // LINGFAN_APPLE_VT_DTS=1       decodeTimeStamp 填 PTS 同值（跳过 Invalid DTS 校验）
    // LINGFAN_APPLE_VT_POOL_SIZE=1 会话属性显式声明 Width/Height
    // LINGFAN_APPLE_VT_FORCE_SW=1  会话禁用硬件加速解码器（VM 无 GPU 时强制软解路径）
    // LINGFAN_APPLE_VT_NO_CALLBACK=1 会话不注册输出回调（解码照常、无帧输出）
    private static readonly bool s_diagBlankLumaProbe = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_BLANK_LUMA_PROBE") == "1";
    private static readonly bool s_diagAsync = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_ASYNC") == "1";
    private static readonly bool s_diagIdrOnly = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_IDR_ONLY") == "1";
    private static readonly bool s_diagNoCopy = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_NO_COPY") == "1";
    private static readonly bool s_diagReadOnly = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_READONLY") == "1";
    private static readonly bool s_diagDts = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_DTS") == "1";
    private static readonly bool s_diagPoolSize = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_POOL_SIZE") == "1";
    private static readonly bool s_diagForceSw = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_FORCE_SW") == "1";
    private static readonly bool s_diagNoCallback = Environment.GetEnvironmentVariable("LINGFAN_APPLE_VT_NO_CALLBACK") == "1";
    private long _callbackCount; // 诊断档回调计数（NO_COPY 下替代出帧判据）

    /// <summary>初始化解码器（依赖倒置：零拷贝生产者经中立桥注入，不感知渲染器实现）。</summary>
    /// <param name="backend">Apple 后端入口。</param>
    /// <param name="logger">日志器。</param>
    /// <param name="gpuFrameProducers">已注册的 GPU 帧生产者集合（可空；无 Metal 渲染器时为空）。</param>
    public AppleVideoDecoder(AppleBackend backend, ILogger<AppleVideoDecoder> logger,
        IEnumerable<IGpuFrameProducer>? gpuFrameProducers = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // Metal 是 Apple 唯一 GPU API：按 ApiType 匹配（与 MF/FFmpeg 同源守卫，不硬编码渲染器类型）。
        _gpuProducer = gpuFrameProducers?.FirstOrDefault(p => p.ApiType == GPUApiType.Metal);
    }

    /// <inheritdoc/>
    public VideoCodec Codec => _codecType;

    /// <inheritdoc/>
    // 仅当会话实际使用硬件解码器且帧以 GPU 纹理交付时报 true；软件解码（含回落）与 CPU 软拷贝交付均报 false。
    public bool IsHardwareAccelerated => _zeroCopyActive && _usingHardwareDecoder;

    /// <inheritdoc/>
    public void Initialize(VideoCodec codec, VideoSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) throw new InvalidOperationException("AppleVideoDecoder 已初始化，不可重复 Initialize。");

        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst())
            throw new PlatformNotSupportedException(
                "Apple 视频解码器仅支持 Apple 运行时（macOS / iOS / Mac Catalyst）。请使用 FFmpeg 作为跨平台后端。");

        // 零拷贝预检（能力自报）：选项开启且 Metal 生产者声明支持 IOSurface 导入才启用；
        // 否则回落软拷贝并打印告警（明确行为，非假绿）。逐帧导入失败仍单帧回落。
        _zeroCopyActive = _backend.Options.EnableVideoToolboxZeroCopy
            && _gpuProducer is not null
            && _gpuProducer.IsImportSupported(GpuFrameImportKind.IOSurface);
        if (_backend.Options.EnableVideoToolboxZeroCopy && !_zeroCopyActive)
            _logger.LogWarning("[APPLE-VID] 零拷贝不可用（Metal 生产者未注册或预检未过），回落 CPU 软拷贝路径。");

        if (codec != VideoCodec.H264 && codec != VideoCodec.H265)
            throw new NotSupportedException($"Apple 视频解码器仅支持 H264 / HEVC，收到 {codec}。");

        _codecType = codec;
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        bool isHevc = codec == VideoCodec.H265;
        var cfg = AvcConfig.Parse(settings.CodecConfiguration, isHevc);
        if (cfg is null || cfg.Sps.Count == 0 || cfg.Pps.Count == 0)
            throw new NotSupportedException(
                "[APPLE-VID] 轨道缺少有效 SPS/PPS（CodecConfiguration 为空或非标准 avcC/hvcC），无法构建 VideoToolbox 格式描述。");

        BuildSession(cfg, isHevc);
        _initialized = true;
        _logger.LogInformation("[APPLE-VID] 初始化完成: {Codec}, SPS={Sps} PPS={Pps} VPS={Vps}, NAL长度={Nal}, 零拷贝={ZeroCopy}",
            codec, cfg.Sps.Count, cfg.Pps.Count, cfg.Vps.Count, cfg.NalLengthSize, _zeroCopyActive);
    }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask; // 实际初始化已在 Initialize(VideoCodec, VideoSettings) 完成
    }

    /// <inheritdoc/>
    public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        ThrowIfDecodeError();

        if (packet is null) return new ValueTask<VideoFrame?>(ReadOutput());

        _pendingInput.Enqueue(packet);
        FeedAndDecode();
        ThrowIfDecodeError();
        return new ValueTask<VideoFrame?>(ReadOutput());
    }

    /// <inheritdoc/>
    public ValueTask<VideoFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();

        ThrowIfDecodeError();
        FeedAndDecode(); // 排空剩余输入（同步解码下通常已空）
        ThrowIfDecodeError();
        CompleteSessionFrames(); // 强制会话交出全部待定尾帧，回调先进入托管重排队列
        FlushReorder(force: true); // 流末不再有新帧到达，重排缓冲里的尾帧按序全部交出
        return new ValueTask<VideoFrame?>(ReadOutput());
    }

    /// <inheritdoc/>
    public void Reset()
    {
        if (_session == nint.Zero) return;

        // 先等待并失效旧会话，阻断旧时间线回调继续写入，再清理托管队列/重排/GOP。
        ReleaseSession(completePending: true);

        DrainAndDispose(_pendingInput);
        DrainAndDispose(_pendingFrames);
        _pendingInput.Clear();
        _pendingFrames.Clear();
        ClearReorder();

        Interlocked.Exchange(ref _decodeError, null);
        _currentPts = default;
        _currentDur = default;
        _currentKey = false;

        // 软件回落状态在本解码器实例内保持：重建会话继续禁用硬件解码器。
        CreateDecompressionSession(softwareOnly: s_diagForceSw || _softwareFallbackActive);
        ResetGopCache();
    }

    private VideoFrame? ReadOutput()
    {
        if (_pendingFrames.Count == 0) return null;
        VideoFrame frame = _pendingFrames.Dequeue();
        _lastDeliveredPts = frame.Timestamp;
        _lastDeliveredDuration = frame.Duration;
        return frame;
    }

    private void EnsureInitialized()
    {
        if (!_initialized || _session == nint.Zero)
            throw new InvalidOperationException("AppleVideoDecoder 尚未 Initialize。");
    }

    private static void DrainAndDispose(Queue<MediaPacket> q)
    {
        while (q.Count > 0) q.Dequeue().Dispose();
    }

    private static void DrainAndDispose(Queue<VideoFrame> q)
    {
        while (q.Count > 0) q.Dequeue().Dispose();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        DisposeCore();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeCore();
    }

    private void DisposeCore()
    {
        // 先等待、失效并释放会话，确保不再有回调访问托管状态，再清理队列与回调句柄。
        ReleaseSession(completePending: false);

        DrainAndDispose(_pendingInput);
        DrainAndDispose(_pendingFrames);
        ClearReorder();
        _gopPackets = null;
        _gopBytes = 0;

        if (_zeroCopyActive || _cpuFrames > 0)
            _logger.LogInformation("[APPLE-VID] 出帧统计: GPU零拷贝={Gpu} CPU软拷贝={Cpu}", _gpuFrames, _cpuFrames);
        if (_blankFrameCount > 0)
            _logger.LogInformation("[APPLE-VID] 硬件解码空亮度帧丢弃={Blank} 软件回落={Fallback}", _blankFrameCount, _softwareFallbackActive);

        if (_formatDescription != nint.Zero)
        {
            AppleRuntime.CFRelease(_formatDescription);
            _formatDescription = nint.Zero;
        }
        if (_gcHandle.IsAllocated) _gcHandle.Free();
    }
}
