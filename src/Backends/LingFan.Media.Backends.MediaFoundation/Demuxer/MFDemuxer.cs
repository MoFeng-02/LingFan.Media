using System.Runtime.Versioning;
using LingFan.Media.Backends.MediaFoundation.Concurrency;
using LingFan.Media.Backends.MediaFoundation.Interop;

namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

/// <summary>
/// 基于 Media Foundation <c>IMFSourceReader</c> 的 <see cref="IMediaDemuxer"/> 实现。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>（与 FFmpegDemuxer 对称）：</para>
/// <list type="bullet">
/// <item><c>OpenAsync</c>：混合——<c>await stream.ConnectAsync</c>（真异步 I/O）+
/// <c>await Task.Run(OpenCore)</c>（<b>伪异步</b>：MFCreateSourceReaderFromURL + 轨道解析为同步 COM 调用，Task.Run 仅卸载到线程池）。</item>
/// <item><c>ReadPacketAsync</c>：<b>伪异步</b>——<c>await Task.Run</c> 卸载 IMFSourceReader.ReadSample（同步 COM 调用）到线程池。</item>
/// <item><c>SeekAsync</c>：<b>伪异步</b>——<c>await Task.Run</c> 卸载 MF seek 到线程池。</item>
/// <item><c>InitializeAsync</c>：接口契约，返回 <c>Task.CompletedTask</c>。</item>
/// <item><c>Close</c> / <c>Dispose</c> / <c>DisposeAsync</c>：同步 COM 释放。</item>
/// </list>
/// <para><b>仅 Windows 可用</b>：非 Windows 平台 OpenAsync 抛 <see cref="PlatformNotSupportedException"/>。</para>
/// <para><b>线程安全</b>：单线程使用（BufferManager 读取线程），非线程安全。</para>
/// <para><b>AOT 兼容</b>：sealed 类，COM 互操作，无反射。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
[UnconditionalSuppressMessage("Trimming", "IL2050",
    Justification = "无 [ComImport]，使用原始 vtable P/Invoke，不会被裁剪器移除。仅 Windows 运行时使用。")]
internal sealed partial class MFDemuxer : IMediaDemuxer
{
    private readonly MFBackend _backend;
    private readonly MfDxgiDeviceManagerProvider? _dxgiManagerProvider;
    private readonly ILogger<MFDemuxer> _logger;

    private IntPtr _sourceReader; // IMFSourceReader*（原始 vtable P/Invoke，非 [ComImport]）
    private IMFSourceReader_ReadSample? _readSample; // 热路径缓存的 vtable 委托

    // 专用单线程调度器：所有 SourceReader COM 调用（OpenCore/ReadPacketCore/SeekAsync）均在此线程执行，
    // 保证 COM 对象单线程亲和，规避跨线程访问导致的原生堆损坏。
    private SingleThreadTaskScheduler? _readerScheduler;
    private TaskFactory? _readerFactory;

    private string? _url;
    private IMediaStream? _stream;
    private MfManagedByteStream? _managedByteStream; // 网络源经受管字节流读取（不把地址交给 MF 网络栈）

    private bool _opened;
    private bool _disposed;

    // 两阶段关闭协议构件：关闸 -> 排空在途原生调用 -> 独占释放或意泄漏。
    private readonly NativeCallGate _readerGate = new();
    private bool _leakedOnClose;   // drain 失败标记：已有意泄漏，禁止任何后续释放尝试

    // 本类自持一份 MF 平台引用（MFStartup/MFShutdown 为进程级引用计数，对象引用不防对方 Dispose）。
    // 泄漏路径不递减：平台须与在途原生调用同存续，否则 MFShutdown 会拆掉仍在执行的 ReadSample。
    private bool _mfStartupAcquired;

    // 防止 Close/Dispose/DisposeAsync 重入。0=未开始，1=已开始。
    // 必须是 Interlocked 原子量而非普通 bool：Dispose(sync) 与 DisposeAsync 若在不同线程并发，
    // 普通 bool 的「读-判-写」非原子，两者可同时通过守卫 则 对同一 IMFSourceReader 执行两次 Marshal.Release
    // 则 引用计数下溢 / 访问违例——正是要根除的原生堆损坏故障族。
    private int _closeStarted;
    private IReadOnlyList<MediaTrack> _tracks = Array.Empty<MediaTrack>();
    private MediaMetadata _metadata = new();

    // 多流交织状态：IMFSourceReader.ReadSample 不接受 ALL_STREAMS（运行时返回 MF_E_INVALID_STREAM），
    // 须逐流调用 ReadSample 后按时间戳挑选最早者，模拟 FFmpeg 的交织输出。
    private int[] _selectedStreamIndices = Array.Empty<int>();
    private readonly Dictionary<int, MediaPacket> _pendingPackets = new();
    private readonly HashSet<int> _exhaustedStreams = new();

    // SourceReader 自带硬解 + DXGI 出样（零拷贝直通）状态
    // 命中时本 demuxer 变成「解封装 + 解码一体」：ReadSample 直接吐已解码帧
    // （GPU 纹理 -> MediaPacket.DecodedFrameResource；退化时 NV12 CPU 字节 -> Data+Width/Height/Stride），
    // 下游 MFVideoDecoder 退化为直通适配器，不再跑自己的 MFT。
    // -1 = 未启用（视频流仍输出压缩裸流，走 MFVideoDecoder MFT 路径）。
    private int _decodedVideoStreamIndex = -1;
    private int _decodedVideoWidth;
    private int _decodedVideoHeight;
    private int _decodedVideoStride;     // NV12 CPU 回落时的行跨度（<=0 表示按紧凑 width 处理）
    private bool _loggedVideoPathOnce;   // 首帧一次性诊断：真零拷贝 vs CPU 回落
    // 路径(1)-A（IMF2DBuffer2）必须用**独立**闸门：CPU 回落的 warning 会先把 _loggedVideoPathOnce
    //    置位，若共用则 [MF-D3D] IMF2DBuffer2 路径的成功日志永远打不出来 —— 表现为「代码在跑但看不见证据」，
    //    极易让人以为改动未生效。诊断闸门与它守护的分支必须一一对应。
    private bool _loggedVideo2DPathOnce; // 首帧一次性诊断：IMF2DBuffer2 真值 pitch 紧凑化路径
    private long _videoZeroCopyFrames;
    private long _videoCpuFrames;
    private bool _hardwareReaderRequested; // SourceReader 创建时是否成功挂上了 D3D 管理器
    private readonly MediaFoundationOptions _options;

    /// <summary>
    /// 初始化 <see cref="MFDemuxer"/> 的新实例。
    /// </summary>
    /// <param name="backend">MF 后端入口（Singleton）。</param>
    /// <param name="dxgiManagerProvider">
    /// DXGI 设备管理器提供者（Singleton）。用于在 SourceReader 上挂 <c>MF_SOURCE_READER_D3D_MANAGER</c>，
    /// 令其内部解码 MFT 在共享 D3D11 设备上分配输出表面，ReadSample 便直接吐 GPU 纹理。
    /// 传 <see langword="null"/> 或其返回 <see cref="IntPtr.Zero"/> 时静默回落「压缩裸流 + MFVideoDecoder 自解码」路径。
    /// </param>
    /// <param name="logger">日志器。</param>
    /// <param name="options">
    /// MF 后端选项。传 <see langword="null"/> 时取默认值（全部启用）。当前仅用到
    /// <see cref="MediaFoundationOptions.EnableReaderDecodeFusion"/>——关闭后跳过 NV12 协商，
    /// 该流继续输出压缩裸流，交由 MFVideoDecoder 自管 MFT 解码（零拷贝定界用）。
    /// </param>
    public MFDemuxer(MFBackend backend, MfDxgiDeviceManagerProvider? dxgiManagerProvider, ILogger<MFDemuxer> logger,
        MediaFoundationOptions? options = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _dxgiManagerProvider = dxgiManagerProvider;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new MediaFoundationOptions();
    }

    /// <inheritdoc/>
    public IReadOnlyList<MediaTrack> Tracks => _tracks;

    /// <inheritdoc/>
    public MediaMetadata Metadata => _metadata;

    /// <inheritdoc/>
    /// <remarks>接口契约：无 I/O，返回 <see cref="Task.CompletedTask"/>。</remarks>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Close() => CloseSync();

    /// <inheritdoc/>
    /// <remarks>接口契约：真异步 drain——关闭时存在真实的等待在途调用，而非同步转发。</remarks>
    public ValueTask DisposeAsync()
    {
        _disposed = true;
        // 快路径：关闭已发起/完成时不再分配状态机。真正的重入互斥在 CloseAsync 内由 Interlocked 完成。
        if (Volatile.Read(ref _closeStarted) != 0) return ValueTask.CompletedTask;
        return CloseAsync();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed = true;
        CloseSync();
    }

    // 两阶段关闭协议
    // (1) BeginClose 关闸 -> (2) WaitDrain 排空在途原生调用 -> (3)【在专用 COM 单元线程上】释放 COM 指针
    // -> (4) 之后才 Shutdown 调度器（放行 CoUninitialize）-> (5) 托管收尾。任一环节失败即有意泄漏。
    //
    // 步骤顺序原则（**勿把 (2) 与 (4) 换回来**）：
    //    若先让专用线程退出（其 Loop 的 finally 执行 CoUninitialize）再在关闭线程上 Marshal.Release：
    //    _sourceReader 是 OpenCore 在专用线程上经 MFCreateSourceReaderFromURL 创建的，
    //    CoUninitialize 会关闭该线程的 COM 库、卸载它加载的 in-proc
    //    server（mfreadwrite/mfplat 等），并在它是最后一个 MTA 成员时拆除整个 MTA。此后那次 Release 跳进
    //    已失效的 vtable 则 原生访问违例 则 确定性的原生堆损坏（关闭顺序固定，非 flaky 竞态）。
    //    则 不变量（COM 单元）：**在专用单元线程上创建的 COM 对象，其 Release 必须在同一线程、且先于该线程 CoUninitialize。**
    //
    // 重入互斥：CloseSync / CloseAsync 共用 _closeStarted 这一 Interlocked 令牌，
    //    「先到者执行完整协议、后到者立即返回」。后到者不会等待协议完成——这是刻意取舍：
    //    并发调用 Dispose 与 DisposeAsync 本身即为调用方误用，此处保证的是**绝不二次 Release**
    //    （二次 Release 会直接引发访问违例），而非为误用提供关闭栅栏。

    // 辅助方法

    /// <summary>
    /// 从 IMediaStream 提取 URL（文件路径或网络 URL）。
    /// </summary>
    private static string? ExtractUrl(IMediaStream stream)
    {
        // 读取 IMediaStream 中性 Location（文件流返回路径、网络流返回 URL；无地址返回 null）。
        // 勿把 stream 强转 FileStream——实际类型为 FileMediaStream，永不命中，所有文件都会返回 null。
        return stream.Location;
    }

    /// <summary>判定地址是否为 http(s)（此类地址必须经受管字节流读取，不得交给 MF 网络栈）。</summary>
    private static bool IsHttpUrl(string location)
        => Uri.TryCreate(location, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

}
