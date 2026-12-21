using System.Collections.Concurrent;
using System.Runtime.Versioning;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.Vulkan;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// Linux 上的 AwAUI 视频渲染器：VAAPI 解码出的 Vulkan GPU 帧经 LingFan 共享表面零拷贝导出为
/// Vulkan 外部内存 FD，由 AwAUI Vulkan 的 <see cref="GpuInteropFeature.ImportTexture"/> 导入上屏；
/// 软件帧以及互操作不可用时走 CPU 位图回退。
/// </summary>
/// <remarks>
/// <para><b>线程模型</b>：<see cref="Present"/> 在播放管线线程调用，写入共享表面并保留一份待处理描述符；
/// <see cref="OnRenderTick"/> 在 AwAUI UI 线程导入纹理、发布并回收退场资源。写入下一帧前生产者会等待
/// 上一帧被 AwAUI 采样且设备完成，这一呈现背压允许阻塞管线线程。</para>
/// <para><b>零拷贝边界</b>：硬件帧在 GPU 内拷入共享 RGBA 图像，不调用 CPU 回读；
/// <see cref="CpuReadbackFrames"/> 恒为 0。</para>
/// <para><b>同步</b>：共享表面源不创建外部信号量，AwAUI 以 <see cref="ExternalGpuSyncKind.ImplicitSameQueue"/>
/// 采样；渲染器在首次采样提交后等待 AwAUI 设备空闲并释放生产闸门。多槽轮换与导入纹理缓存保证后续 UI 重绘
/// 读取稳定槽位，不会与生产者覆写下一槽发生竞争。</para>
/// <para><b>依赖</b>：宿主须调用 <c>AddVulkanRenderer()</c>（提供 Vulkan 共享设备与 <see cref="VulkanRendererFactory"/>）、
/// <c>AddVaApi()</c>（Linux VAAPI 导出）及 <c>AddAwAuiVideoRenderer()</c>，并让 AwAUI 使用 Vulkan GPU 后端。</para>
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed partial class AwAuiLinuxVideoRenderer : IAwAuiVideoRenderer, IAwAuiVideoStats
{
    private static readonly TimeSpan s_presentationLatency = TimeSpan.FromMilliseconds(16);
    private static readonly ExternalGpuFrameSync s_hardwareSync = new()
    {
        Kind = ExternalGpuSyncKind.ImplicitSameQueue,
    };

    private readonly ILogger _logger;
    private readonly ISharedGpuSurfaceSourceFactory? _surfaceFactory;
    private readonly GpuSurface _surface = new();
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _interopReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<Bitmap> _retiredBitmaps = new();
    private readonly ConcurrentQueue<ImportedGpuTexture> _retiredImports = new();
    private readonly ManualResetEventSlim _produceGate = new(true);

    private volatile GpuInteropFeature? _interop;
    private volatile ISharedGpuSurfaceSource? _source;
    private volatile bool _disposed;
    private volatile bool _attached;

    private ImportedGpuTexture? _currentHardware;
    private PendingHardware? _pendingHardware;
    private readonly Dictionary<(ulong Version, nint Handle), ImportedGpuTexture> _hardwareTextures = new();
    private ulong _hardwareVersion;
    private nint _deviceHandle;
    private bool _lastPublishedSoftware;

    // 已发布到 GpuSurface 的最新位图（_gate 保护）。被新帧替换后进入 _retiredBitmaps，
    // 只在 UI 线程的帧节拍开始处释放，此时上一帧渲染（含并行分带）已经结束。
    private Bitmap? _latestBitmap;

    private long _hardwareFramesSeen;
    private long _softwareFramesSeen;
    private long _hardwareExported;
    private long _gpuImportedPresented;
    private long _bitmapPresented;
    private long _skippedFrames;
    private long _droppedFrames;
    private long _importFailures;
    private long _hardwareExportFailures;
    private long _pendingDroppedFrames;
    private long _bitmapDecodeFailures;
    private long _contextLostCount;

    private bool _firstImportLogged;
    private bool _hardwareExportFailureLogged;
    private bool _importFailureLogged;
    private bool _bitmapDecodeFailureLogged;

    /// <summary>初始化 <see cref="AwAuiLinuxVideoRenderer"/> 的新实例。</summary>
    /// <param name="surfaceFactory">Vulkan 共享表面源工厂；为 null 表示宿主未注册 Vulkan 渲染器，仅软件位图可用。</param>
    /// <param name="logger">日志。</param>
    internal AwAuiLinuxVideoRenderer(ISharedGpuSurfaceSourceFactory? surfaceFactory, ILogger logger)
    {
        _surfaceFactory = surfaceFactory;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public GpuSurface Surface => _surface;

    /// <inheritdoc/>
    public bool IsGpuInteropActive => _interop is { IsAvailable: true } && _source is not null;

    /// <inheritdoc/>
    public TimeSpan PresentationLatency => s_presentationLatency;

    /// <summary>收到的 Vulkan GPU 硬件帧数。</summary>
    public long HardwareFramesSeen => Interlocked.Read(ref _hardwareFramesSeen);

    /// <summary>收到的软件帧数。</summary>
    public long SoftwareFramesSeen => Interlocked.Read(ref _softwareFramesSeen);

    /// <summary>成功写入共享表面的硬件帧数。</summary>
    public long HardwareExported => Interlocked.Read(ref _hardwareExported);

    /// <summary>硬件帧成功导入 AwAUI 并发布到 <see cref="GpuSurface"/> 的帧数。</summary>
    public long GpuImportedPresented => Interlocked.Read(ref _gpuImportedPresented);

    /// <summary>CPU 位图成功发布的帧数（软件帧回退）。</summary>
    public long BitmapPresented => Interlocked.Read(ref _bitmapPresented);

    /// <summary>GPU 帧经 CPU 回读上屏的帧数；Linux 硬件路径不执行回读，恒为 0。</summary>
    public long CpuReadbackFrames => 0;

    /// <summary>不支持的帧资源或格式而被跳过的帧数。</summary>
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    /// <summary>渲染器已解绑或释放后仍被投递而丢弃的帧数。</summary>
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    /// <summary>AwAUI 导入外部纹理失败或互操作不可用的硬件帧数。</summary>
    public long ImportFailures => Interlocked.Read(ref _importFailures);

    /// <summary>共享表面写入失败或互操作未就绪而拒绝的硬件帧数。</summary>
    public long HardwareExportFailures => Interlocked.Read(ref _hardwareExportFailures);

    /// <summary>软件帧转位图失败的次数。</summary>
    public long BitmapDecodeFailures => Interlocked.Read(ref _bitmapDecodeFailures);

    /// <summary>硬解待处理槽被更新的帧覆盖的次数。</summary>
    public long PendingDroppedFrames => Interlocked.Read(ref _pendingDroppedFrames);

    /// <summary>AwAUI GPU 上下文丢失的次数。</summary>
    public long ContextLostCount => Interlocked.Read(ref _contextLostCount);

    /// <inheritdoc/>
    public async Task<bool> WaitForInteropAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            return await _interopReady.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public void OnRenderTick(GpuViewportFrameEventArgs args)
    {
        if (_disposed)
            return;
        DrainRetiredBitmaps();
        RetireInvalidHardware();
        TickHardwarePending();
        DrainRetiredImports();
    }

    /// <inheritdoc/>
    public void OnContextLost()
    {
        Interlocked.Increment(ref _contextLostCount);
        _interop = null;
        _produceGate.Set();
        _logger.LogWarning("AwAUI Linux GPU 互操作上下文丢失，后续硬件帧无法导入。");
    }

    private bool TryPresent(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_disposed)
        {
            Interlocked.Increment(ref _droppedFrames);
            return false;
        }

        if (frame.Resource is IGpuTextureResource gpu)
            return PresentHardware(frame, gpu);
        if (frame.Resource is SoftwareFrameResource software)
            return PresentSoftwareFrame(frame, software);

        Interlocked.Increment(ref _skippedFrames);
        return false;
    }

    private void LogHardwareExportFailure(Exception? failure)
    {
        if (_hardwareExportFailureLogged)
            return;
        _hardwareExportFailureLogged = true;
        _logger.LogWarning(failure, "Linux 硬件帧写入共享表面失败，后续同类失败只计数不刷日志。");
    }

    private void LogImportFailure(Exception ex)
    {
        if (_importFailureLogged)
            return;
        _importFailureLogged = true;
        _logger.LogWarning(ex, "AwAUI Vulkan 导入共享表面纹理失败，硬件帧被丢弃；后续同类失败只计数不刷日志。");
    }

    private void LogBitmapDecodeFailure(string reason, Exception? exception = null)
    {
        if (_bitmapDecodeFailureLogged)
            return;
        _bitmapDecodeFailureLogged = true;
        if (exception is null)
            _logger.LogWarning("Linux 软件帧转位图失败，后续同类帧只计数不刷日志：{Reason}", reason);
        else
            _logger.LogWarning(exception, "Linux 软件帧转位图失败，后续同类帧只计数不刷日志：{Reason}", reason);
    }
}
