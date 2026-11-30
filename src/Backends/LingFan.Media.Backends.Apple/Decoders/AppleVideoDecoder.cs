using System.Runtime.CompilerServices;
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
/// <para><b>分部划分</b>：Decode 分部管解码通路（喂入/同步回调/软件帧拷贝）。本文件为会话构建、契约入口与生命周期。</para>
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

    private bool _initialized;
    private bool _disposed;

    // 诊断档（环境变量门控，默认全关=现行为；崩溃排障期单变量对照用，收口后移除）：
    // LINGFAN_APPLE_VT_ASYNC=1     异步解码标志 + 逐帧 WaitForAsynchronousFrames 排空（走会话异步内部路径）
    // LINGFAN_APPLE_VT_IDR_ONLY=1  仅喂关键帧（确认崩溃是否与参考帧相关；输出不连续属预期）
    // LINGFAN_APPLE_VT_NO_COPY=1   回调只计数不拷贝（区分「拷贝段崩溃」与「VT 内部崩溃」；不出帧属预期）
    // LINGFAN_APPLE_VT_READONLY=1  软拷贝锁定改只读锁（走不同 CV 内部路径）
    // LINGFAN_APPLE_VT_DTS=1       decodeTimeStamp 填 PTS 同值（排除 Invalid DTS 校验）
    // LINGFAN_APPLE_VT_POOL_SIZE=1 会话属性显式声明 Width/Height
    // LINGFAN_APPLE_VT_FORCE_SW=1  会话禁用硬件加速解码器（VM 无 GPU 时强制软解路径）
    // LINGFAN_APPLE_VT_NO_CALLBACK=1 会话不注册输出回调（解码照常、无帧输出；验证「无托管回调帧时栈扫描是否安全」）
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
    // VideoToolbox 本身是硬件解码器（Apple 媒体引擎）；零拷贝激活时交付 GPU 纹理帧报 true。
    // 软拷贝路径（CPU 回读）报 false——高复杂度内容正确触发「可能无法实时」告警，不假绿。
    public bool IsHardwareAccelerated => _zeroCopyActive;

    /// <inheritdoc/>
    public void Initialize(VideoCodec codec, VideoSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) throw new InvalidOperationException("AppleVideoDecoder 已初始化，不可重复 Initialize。");

        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS())
            throw new PlatformNotSupportedException(
                "Apple 视频解码器仅支持 Apple 运行时（macOS / iOS）。请使用 FFmpeg 作为跨平台后端。");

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

    private void BuildSession(AvcConfig cfg, bool isHevc)
    {
        // 参数集顺序：H264=[SPS,PPS]；HEVC=[VPS,SPS,PPS]
        var allSets = isHevc
            ? cfg.Vps.Concat(cfg.Sps).Concat(cfg.Pps).ToList()
            : cfg.Sps.Concat(cfg.Pps).ToList();

        var handles = new GCHandle[allSets.Count];
        var ptrs = new nint[allSets.Count];
        var sizes = new nuint[allSets.Count];
        try
        {
            for (int i = 0; i < allSets.Count; i++)
            {
                handles[i] = GCHandle.Alloc(allSets[i], GCHandleType.Pinned);
                ptrs[i] = handles[i].AddrOfPinnedObject();
                sizes[i] = (nuint)allSets[i].Length;
            }

            nint fmtDesc;
            fixed (nint* pp = ptrs)
            fixed (nuint* ps = sizes)
            {
                // allocator 传 Zero（kCFAllocatorDefault）：kCFAllocatorNull 是「不分配内存」分配器，
                // 用于 Create 系 API 会致内部分配失败（kCMBaseObjectError_AllocationFailed）。
                int st = isHevc
                    ? AppleRuntime.CMVideoFormatDescriptionCreateFromHEVCParameterSets(
                        nint.Zero, (nuint)allSets.Count, (nint)pp, (nint)ps,
                        cfg.NalLengthSize, nint.Zero, out fmtDesc)
                    : AppleRuntime.CMVideoFormatDescriptionCreateFromH264ParameterSets(
                        nint.Zero, (nuint)allSets.Count, (nint)pp, (nint)ps,
                        cfg.NalLengthSize, out fmtDesc);
                if (st != AppleRuntime.noErr || fmtDesc == nint.Zero)
                    throw new NotSupportedException(
                        $"[APPLE-VID] CMVideoFormatDescription 创建失败 (status={st}, sets={allSets.Count}, " +
                        $"sps={cfg.Sps.Count}, pps={cfg.Pps.Count}, vps={cfg.Vps.Count}, nalLen={cfg.NalLengthSize}, " +
                        $"sps0Len={cfg.Sps.FirstOrDefault()?.Length ?? 0}, sps0Head={(cfg.Sps.Count > 0 && cfg.Sps[0].Length > 0 ? cfg.Sps[0][0] : -1)})。");
            }

            _formatDescription = fmtDesc;

            // 目标像素格式：NV12（VideoToolbox 默认）。零拷贝激活时要求 IOSurface-backed 输出
            // （IOSurfaceProperties 空字典），软拷贝路径不需要。
            nint destAttrs = AppleAvFoundation.CreatePixelBufferAttributes(
                AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange, iosurface: _zeroCopyActive,
                width: _settings.Width ?? 0, height: _settings.Height ?? 0, explicitSize: s_diagPoolSize);
            if (s_diagPoolSize)
                Console.WriteLine($"[VT-DIAG] pool-size 档: {_settings.Width}x{_settings.Height}");

            _gcHandle = GCHandle.Alloc(this);
            var cb = new AppleRuntime.VTDecompressionOutputCallbackRecord
            {
                decompressionOutputCallback =
                    (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, uint, nint, nint, nint, void>)&OnDecompressed,
                decompressionOutputRefCon = GCHandle.ToIntPtr(_gcHandle),
            };

            int vst;
            unsafe
            {
                // 诊断档 FORCE_SW=1：会话规格禁用硬件加速解码器（kVTVideoDecoderSpecification_EnableHardwareAcceleratedVideoDecoder=false）
                nint spec = nint.Zero;
                if (s_diagForceSw)
                {
                    nint pool2 = AppleRuntime.objc_autoreleasePoolPush();
                    nint d = AppleRuntime.objc_msgSend(AppleRuntime.Class("NSMutableDictionary"), AppleRuntime.Sel("alloc"));
                    d = AppleRuntime.objc_msgSend(d, AppleRuntime.Sel("init")); // +1 自有，池弹出不影响
                    nint k = AppleRuntime.MakeNSString("EnableHardwareAcceleratedVideoDecoder");
                    nint v = AppleRuntime.objc_msgSend(AppleRuntime.Class("NSNumber"), AppleRuntime.Sel("numberWithBool:"), (byte)0);
                    AppleRuntime.objc_msgSend(d, AppleRuntime.Sel("setObject:forKey:"), v, k);
                    AppleRuntime.objc_autoreleasePoolPop(pool2);
                    spec = d;
                    Console.WriteLine("[VT-DIAG] force-sw 档: 禁用硬件加速解码器");
                }
                var cp = &cb;
                // 诊断档 NO_CALLBACK=1：不注册输出回调（outputCallback=NULL 合法；解码照常但无帧输出）。
                // 用途：验证「VT 原生线程上无 UnmanagedCallersOnly 托管帧时，后台 GC 栈扫描是否安全」。
                nint cbPtr = s_diagNoCallback ? nint.Zero : (nint)cp;
                if (s_diagNoCallback) Console.WriteLine("[VT-DIAG] no-callback 档: 会话不注册输出回调");
                vst = AppleRuntime.VTDecompressionSessionCreate(
                    nint.Zero, fmtDesc, spec, destAttrs, cbPtr, out _session); // allocator=Default（Null 分配器不分配内存，Create 系必失败）
                if (spec != nint.Zero) AppleRuntime.CFRelease(spec);
            }

            AppleRuntime.CFRelease(destAttrs); // session 已按需在内部 retain

            if (vst != AppleRuntime.noErr || _session == nint.Zero)
                throw new NotSupportedException($"[APPLE-VID] VTDecompressionSession 创建失败 (status={vst})。");
        }
        finally
        {
            foreach (var h in handles)
                if (h.IsAllocated) h.Free();
        }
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

        if (packet is null) return new ValueTask<VideoFrame?>(ReadOutput());

        _pendingInput.Enqueue(packet);
        FeedAndDecode();
        return new ValueTask<VideoFrame?>(ReadOutput());
    }

    /// <inheritdoc/>
    public ValueTask<VideoFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();

        FeedAndDecode(); // 排空剩余输入（同步解码下通常已空）
        return new ValueTask<VideoFrame?>(ReadOutput());
    }

    /// <inheritdoc/>
    public void Reset()
    {
        if (_session == nint.Zero) return;
        DrainAndDispose(_pendingInput);
        DrainAndDispose(_pendingFrames);
        _pendingInput.Clear();
        _pendingFrames.Clear();
    }

    private VideoFrame? ReadOutput()
        => _pendingFrames.Count > 0 ? _pendingFrames.Dequeue() : null;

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
        DrainAndDispose(_pendingInput);
        DrainAndDispose(_pendingFrames);

        if (_zeroCopyActive || _cpuFrames > 0)
            _logger.LogInformation("[APPLE-VID] 出帧统计: GPU零拷贝={Gpu} CPU软拷贝={Cpu}", _gpuFrames, _cpuFrames);

        if (_session != nint.Zero)
        {
            // 异步档：invalidate 前排空在途帧（同步档逐帧已排空，此调用为无害空转）
            if (s_diagAsync)
                AppleRuntime.VTDecompressionSessionWaitForAsynchronousFrames(_session);
            AppleRuntime.VTDecompressionSessionInvalidate(_session);
            AppleRuntime.CFRelease(_session);
            _session = nint.Zero;
        }
        if (_formatDescription != nint.Zero)
        {
            AppleRuntime.CFRelease(_formatDescription);
            _formatDescription = nint.Zero;
        }
        if (_gcHandle.IsAllocated) _gcHandle.Free();
    }
}
