using System.Collections.Concurrent;
using System.Runtime.Versioning;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.D3D11;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// Windows 上的 AwAUI 视频渲染器：硬解 GPU 帧走 D3D11 VideoProcessor → DXGI 共享 NT 句柄
/// → AwAUI <see cref="GpuInteropFeature.ImportTexture"/> → <see cref="GpuSurface.Present"/>；
/// 软件帧以及无 GPU 互操作/硬解导出失败时走 CPU 位图 → <see cref="GpuSurface.PresentSoftwareFallback"/>。
/// </summary>
/// <remarks>
/// <para><b>线程模型</b>：<see cref="Present"/> 由播放管线线程调用，只做原生 GPU 转换/共享句柄导出与
/// CPU 位图转换，并把待上屏的导入描述放进单槽待处理位；<see cref="OnRenderTick"/> 在 AwAUI UI/渲染线程上
/// 执行，负责创建 SRV（<see cref="GpuInteropFeature.ImportTexture"/>）、发布到 <see cref="GpuSurface"/> 与释放退场纹理。
/// 宿主通常经 <see cref="VideoView"/> 使用本渲染器，由视图绑定三个视口回调并订阅播放器帧事件。</para>
/// <para><b>零拷贝边界</b>：硬解帧在管线线程经 <c>ID3D11VideoProcessor::VideoProcessorBlt</c> 在 GPU 内转成 BGRA，
/// 不调用 <see cref="IGpuTextureResource.ReadbackToCpu"/>；<see cref="CpuReadbackFrames"/> 在正常硬解路径应为 0。</para>
/// <para><b>所有权</b>：不接管 <see cref="VideoFrame"/>；<see cref="Dispose"/> 须在播放停止后于 UI 线程调用。
/// 依赖宿主先通过 <c>AddD3D11Renderer()</c> 注册共享 <see cref="IGpuDeviceContext"/>，否则硬解帧无法在 GPU 内转换。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class AwAuiWindowsVideoRenderer : IAwAuiVideoRenderer, IAwAuiVideoStats
{
    // 提交到 AwAUI 后的呈现提前量：一个 60Hz 刷新周期，与其它宿主渲染器保持一致。
    private static readonly TimeSpan s_presentationLatency = TimeSpan.FromMilliseconds(16);

    private static readonly ExternalGpuFrameSync s_hardwareSync = new()
    {
        Kind = ExternalGpuSyncKind.DxgiKeyedMutex,
        AcquireKey = 0,
        ReleaseKey = 0,
    };

    private readonly GpuSurface _surface = new();
    private readonly IGpuDeviceContext? _gpuContext;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _interopReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<Bitmap> _retiredBitmaps = new();
    private readonly ConcurrentQueue<ImportedGpuTexture> _retiredImported = new();

    private volatile GpuInteropFeature? _interop;
    private volatile bool _disposed;
    private volatile bool _attached;

    // 管线线程 → UI 线程的单槽硬解待上屏句柄（NT 句柄 + 转换器保留的原纹理引用），由 _gate 保护。
    private bool _hasPendingHardware;
    private IntPtr _pendingHandle;
    private IntPtr _pendingTexture;
    private int _pendingWidth;
    private int _pendingHeight;

    // 仅 UI 线程读写：当前发布在 GpuSurface 上的硬解导入纹理（保持存活到被下一帧替换）。
    private ImportedGpuTexture? _currentHardware;

    // 已发布到 GpuSurface 的最新位图（_gate 保护）。被新帧替换后进入 _retiredBitmaps，
    // 只在 UI 线程的帧节拍开始处释放，此时上一帧渲染（含并行分带）已经结束。
    private Bitmap? _latestBitmap;

    // 仅管线线程使用：NV12/P010 → BGRA 的 D3D11 VideoProcessor 转换器（惰性创建）。
    private D3D11Nv12ToRgbaConverter? _converter;
    private bool _converterUnavailable;

    private long _hardwareFramesSeen;
    private long _softwareFramesSeen;
    private long _hardwareExported;
    private long _gpuImportedPresented;
    private long _bitmapPresented;
    private long _cpuReadbackFrames;
    private long _skippedFrames;
    private long _droppedFrames;
    private long _importFailures;
    private long _hardwareExportFailures;
    private long _pendingDroppedFrames;
    private long _bitmapDecodeFailures;
    private long _contextLostCount;

    private bool _hardwareExportFailureLogged;
    private bool _importFailureLogged;
    private bool _bitmapDecodeFailureLogged;

    /// <summary>
    /// 初始化 <see cref="AwAuiWindowsVideoRenderer"/> 的新实例。
    /// </summary>
    /// <param name="gpuContext">D3D11 共享设备上下文（硬解帧与 VideoProcessor 转换在同一设备；可为 null）。</param>
    /// <param name="logger">日志。</param>
    public AwAuiWindowsVideoRenderer(IGpuDeviceContext? gpuContext, ILogger logger)
    {
        _gpuContext = gpuContext;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public GpuSurface Surface => _surface;

    /// <inheritdoc/>
    public bool IsGpuInteropActive => _interop is { IsAvailable: true };

    /// <inheritdoc/>
    public TimeSpan PresentationLatency => s_presentationLatency;

    /// <summary>收到的硬解 GPU 帧数（<see cref="IGpuTextureResource"/>）。</summary>
    public long HardwareFramesSeen => Interlocked.Read(ref _hardwareFramesSeen);

    /// <summary>收到的软件帧数（<see cref="SoftwareFrameResource"/>）。</summary>
    public long SoftwareFramesSeen => Interlocked.Read(ref _softwareFramesSeen);

    /// <summary>VideoProcessor 成功导出共享 NT 句柄的帧数。</summary>
    public long HardwareExported => Interlocked.Read(ref _hardwareExported);

    /// <summary>硬解帧成功导入 AwAUI 并发布到 <see cref="GpuSurface"/> 的帧数（含后续被 Mailbox 覆盖的帧）。</summary>
    public long GpuImportedPresented => Interlocked.Read(ref _gpuImportedPresented);

    /// <summary>CPU 位图（软件帧回退或 GPU 回读回退）成功发布的帧数。</summary>
    public long BitmapPresented => Interlocked.Read(ref _bitmapPresented);

    /// <summary>调用 <see cref="IGpuTextureResource.ReadbackToCpu"/> 的帧数（正常硬解路径应为 0）。</summary>
    public long CpuReadbackFrames => Interlocked.Read(ref _cpuReadbackFrames);

    /// <summary>不支持的帧资源/格式或转换失败而被跳过的帧数。</summary>
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    /// <summary>渲染器已解绑或释放后仍被投递而丢弃的帧数。</summary>
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    /// <summary>AwAUI 导入外部纹理失败的次数。</summary>
    public long ImportFailures => Interlocked.Read(ref _importFailures);

    /// <summary>软件帧转位图或硬解回读转位图失败的次数。</summary>
    public long BitmapDecodeFailures => Interlocked.Read(ref _bitmapDecodeFailures);

    /// <summary>硬解帧共享句柄导出失败的次数（之后该帧回落 CPU 回读）。</summary>
    public long HardwareExportFailures => Interlocked.Read(ref _hardwareExportFailures);

    /// <summary>硬解待处理槽被更新的帧覆盖而回收旧句柄的次数。</summary>
    public long PendingDroppedFrames => Interlocked.Read(ref _pendingDroppedFrames);

    /// <summary>AwAUI GPU 上下文丢失的次数。</summary>
    public long ContextLostCount => Interlocked.Read(ref _contextLostCount);

    /// <summary>
    /// 等待 AwAUI 报告一次 GPU 互操作状态（含“不可用”结论）。
    /// </summary>
    /// <param name="timeout">等待上限。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>互操作可用返回 <see langword="true"/>；不可用或超时返回 <see langword="false"/>。</returns>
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
    public void OnInteropReady(GpuViewportReadyEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        bool usable = false;
        if (args.Interop is { } interop)
        {
            try
            {
                usable = interop.IsAvailable
                    && interop.SupportedHandleKinds.Contains(ExternalGpuHandleKind.DxgiNtHandle)
                    && interop.SupportedSyncKinds.Contains(ExternalGpuSyncKind.DxgiKeyedMutex);
                if (usable)
                {
                    _interop = interop;
                    _logger.LogInformation(
                        "AwAUI GPU 互操作就绪：backend={Backend} adapterLuid={Luid} handles=[{Handles}] sync=[{Sync}]。",
                        interop.BackendApi,
                        Convert.ToHexString(interop.AdapterLuid.Span),
                        string.Join(",", interop.SupportedHandleKinds),
                        string.Join(",", interop.SupportedSyncKinds));
                }
                else
                {
                    _logger.LogWarning(
                        "AwAUI GPU 互操作能力不足（可用={Available}，句柄=[{Handles}]，同步=[{Sync}]），视频走软件位图回退。",
                        interop.IsAvailable,
                        string.Join(",", interop.SupportedHandleKinds),
                        string.Join(",", interop.SupportedSyncKinds));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "查询 AwAUI GPU 互操作能力失败，视频走软件位图回退。");
            }
        }
        else
        {
            _logger.LogInformation("AwAUI 运行在软件渲染后端（Interop == null），视频走软件位图回退。");
        }

        _interopReady.TrySetResult(usable);
    }

    /// <inheritdoc/>
    public void OnRenderTick(GpuViewportFrameEventArgs args)
    {
        if (_disposed)
            return;
        DrainRetiredBitmaps();
        DrainRetiredImported();
        TickHardwarePending();
    }

    /// <inheritdoc/>
    public void OnContextLost()
    {
        Interlocked.Increment(ref _contextLostCount);
        _interop = null;
        _logger.LogWarning("AwAUI GPU 互操作报告上下文丢失，后续硬解帧回退为 CPU 回读位图。");
    }

    /// <summary>
    /// 呈现一帧视频的内部入口（管线线程调用）。不接管帧所有权。
    /// </summary>
    private bool TryPresent(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_disposed)
        {
            Interlocked.Increment(ref _droppedFrames);
            return false;
        }

        if (frame.Resource is IGpuTextureResource gpu)
            return PresentGpuFrame(frame, gpu);
        if (frame.Resource is SoftwareFrameResource software)
            return PresentSoftwareFrame(frame, software);

        Interlocked.Increment(ref _skippedFrames);
        return false;
    }

    private void DrainRetiredImported()
    {
        while (_retiredImported.TryDequeue(out ImportedGpuTexture? texture))
            DisposeImportedQuietly(texture);
    }

    private void DisposeImportedQuietly(ImportedGpuTexture texture)
    {
        try
        {
            texture.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "释放 AwAUI 导入纹理失败。");
        }
    }

    private void LogHardwareExportFailure(Exception? failure)
    {
        if (_hardwareExportFailureLogged)
            return;
        _hardwareExportFailureLogged = true;
        _logger.LogWarning(failure, "硬解帧 GPU 转换/共享句柄导出失败，本帧及后续失败帧回落 CPU 回读。");
    }

    private void LogImportFailure(Exception ex)
    {
        if (_importFailureLogged)
            return;
        _importFailureLogged = true;
        _logger.LogWarning(ex, "AwAUI ImportTexture 失败，本帧丢弃。");
    }

    private void LogBitmapDecodeFailure(string reason, Exception? exception = null)
    {
        if (_bitmapDecodeFailureLogged)
            return;
        _bitmapDecodeFailureLogged = true;
        if (exception is null)
            _logger.LogWarning("软件帧转位图失败，后续同类帧只计数不刷日志：{Reason}", reason);
        else
            _logger.LogWarning(exception, "软件帧转位图失败，后续同类帧只计数不刷日志：{Reason}", reason);
    }
}
