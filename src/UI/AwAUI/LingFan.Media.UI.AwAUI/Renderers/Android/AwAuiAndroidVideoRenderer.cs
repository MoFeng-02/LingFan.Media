using System.Collections.Concurrent;
using System.Runtime.Versioning;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// Android 上的 AwAUI 视频渲染器：硬件帧（MediaCodec 产出的 RGBA <c>AHardwareBuffer</c>）经
/// AwAUI GLES 的 <c>HardwareBuffer</c> 导入后发布到 <see cref="GpuSurface"/>；软件帧经 CPU 位图回退。
/// </summary>
/// <remarks>
/// <para><b>线程模型</b>：<see cref="Present"/> 由播放管线线程调用，只校验并保留一份 AHardwareBuffer 引用，
/// 把帧放入单槽待处理位；<see cref="OnRenderTick"/> 在 AwAUI UI/渲染线程上执行，负责
/// <see cref="GpuInteropFeature.ImportTexture"/>、<see cref="GpuSurface.Present"/> 与退场资源回收。
/// 宿主通常经 <see cref="VideoView"/> 使用本渲染器。</para>
/// <para><b>零拷贝边界</b>：MediaCodec 桥接在交付 AHB 前完成 GPU 写入；本渲染器不复制像素，
/// 也不调用 CPU 回读。导入失败或 AwAUI 运行在软件渲染后端时硬件帧无法显示，宿主应改用软件解码帧。</para>
/// <para><b>所有权</b>：不接管 <see cref="VideoFrame"/>；待上屏与已导入纹理各通过
/// <see cref="AndroidHardwareBufferFrameResource.TryRetain"/> 持有一份 AHB 引用，
/// 在纹理退场、清空或释放时归还。</para>
/// <para><b>依赖</b>：需要解码后端开启 MediaCodec 硬件零拷贝（<c>EnableHardwareZeroCopy</c>）与
/// AwAUI GPU 渲染后端；AwAUI 的 GLES 设备须自报支持
/// <see cref="ExternalGpuHandleKind.HardwareBuffer"/>。</para>
/// </remarks>
[SupportedOSPlatform("android")]
public sealed partial class AwAuiAndroidVideoRenderer : IAwAuiVideoRenderer, IAwAuiVideoStats
{
    // 提交到 AwAUI 后的呈现提前量：一个 60Hz 刷新周期，与其它宿主渲染器保持一致。
    private static readonly TimeSpan s_presentationLatency = TimeSpan.FromMilliseconds(16);

    // MediaCodec 桥接在交付 AHB 前已经 glFinish；AwAUI GLES 互操作只自报 ImplicitSameQueue。
    private static readonly ExternalGpuFrameSync s_hardwareSync = new()
    {
        Kind = ExternalGpuSyncKind.ImplicitSameQueue,
    };

    private readonly GpuSurface _surface = new();
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _interopReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<Bitmap> _retiredBitmaps = new();
    private readonly ConcurrentQueue<RetainedImport> _retiredImports = new();

    private volatile GpuInteropFeature? _interop;
    private volatile bool _disposed;
    private volatile bool _attached;

    // 管线线程 → UI 线程的单槽硬解待处理帧；持有 TryRetain 得到的一份 AHB 引用。
    private AndroidHardwareBufferFrameResource? _pendingHardware;

    // 仅 UI 线程写入：当前发布在 GpuSurface 上的硬解导入纹理及其 AHB 寿命引用。
    private ImportedGpuTexture? _currentHardware;
    private AndroidHardwareBufferFrameResource? _currentHardwareOwner;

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

    /// <summary>
    /// 初始化 <see cref="AwAuiAndroidVideoRenderer"/> 的新实例。
    /// </summary>
    /// <param name="logger">日志。</param>
    public AwAuiAndroidVideoRenderer(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public GpuSurface Surface => _surface;

    /// <inheritdoc/>
    public bool IsGpuInteropActive => _interop is { IsAvailable: true };

    /// <inheritdoc/>
    public TimeSpan PresentationLatency => s_presentationLatency;

    /// <summary>收到的 Android 硬件解码帧数（<see cref="AndroidHardwareBufferFrameResource"/>）。</summary>
    public long HardwareFramesSeen => Interlocked.Read(ref _hardwareFramesSeen);

    /// <summary>收到的软件帧数（<see cref="SoftwareFrameResource"/>）。</summary>
    public long SoftwareFramesSeen => Interlocked.Read(ref _softwareFramesSeen);

    /// <summary>成功取得 AHB 引用并放入待处理槽的硬件帧数。</summary>
    public long HardwareExported => Interlocked.Read(ref _hardwareExported);

    /// <summary>硬解帧成功导入 AwAUI 并发布到 <see cref="GpuSurface"/> 的帧数。</summary>
    public long GpuImportedPresented => Interlocked.Read(ref _gpuImportedPresented);

    /// <summary>CPU 位图成功发布的帧数（软件帧回退）。</summary>
    public long BitmapPresented => Interlocked.Read(ref _bitmapPresented);

    /// <summary>GPU 帧经 CPU 回读上屏的帧数；Android 不执行 AHB 回读，恒为 0。</summary>
    public long CpuReadbackFrames => 0;

    /// <summary>不支持的帧资源/格式或转换失败而被跳过的帧数。</summary>
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    /// <summary>渲染器已解绑或释放后仍被投递而丢弃的帧数。</summary>
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    /// <summary>AwAUI 导入外部纹理失败或互操作不可用的硬件帧数。</summary>
    public long ImportFailures => Interlocked.Read(ref _importFailures);

    /// <summary>软件帧转位图失败的次数。</summary>
    public long BitmapDecodeFailures => Interlocked.Read(ref _bitmapDecodeFailures);

    /// <summary>AHB 句柄无效、格式不支持或取得共享引用失败的次数。</summary>
    public long HardwareExportFailures => Interlocked.Read(ref _hardwareExportFailures);

    /// <summary>硬解待处理槽被更新的帧覆盖而回收旧帧的次数。</summary>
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
                    && interop.SupportedHandleKinds.Contains(ExternalGpuHandleKind.HardwareBuffer)
                    && interop.SupportedSyncKinds.Contains(ExternalGpuSyncKind.ImplicitSameQueue);
                if (usable)
                {
                    _interop = interop;
                    _logger.LogInformation(
                        "AwAUI Android GPU 互操作就绪：backend={Backend} handles=[{Handles}] sync=[{Sync}]。",
                        interop.BackendApi,
                        string.Join(",", interop.SupportedHandleKinds),
                        string.Join(",", interop.SupportedSyncKinds));
                }
                else
                {
                    _logger.LogWarning(
                        "AwAUI Android GPU 互操作能力不足（可用={Available}，句柄=[{Handles}]，同步=[{Sync}]），硬件帧将无法显示。",
                        interop.IsAvailable,
                        string.Join(",", interop.SupportedHandleKinds),
                        string.Join(",", interop.SupportedSyncKinds));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "查询 AwAUI Android GPU 互操作能力失败，硬件帧将无法显示。");
            }
        }
        else
        {
            _logger.LogInformation("AwAUI 运行在软件渲染后端（Interop == null），硬件 AHB 帧无法显示，请使用软件解码帧。");
        }

        _interopReady.TrySetResult(usable);
    }

    /// <inheritdoc/>
    public void OnRenderTick(GpuViewportFrameEventArgs args)
    {
        if (_disposed)
            return;
        DrainRetiredBitmaps();
        DrainRetiredImports();
        RetireInvalidHardware();
        TickHardwarePending();
    }

    /// <inheritdoc/>
    public void OnContextLost()
    {
        Interlocked.Increment(ref _contextLostCount);
        _interop = null;
        _logger.LogWarning("AwAUI GPU 互操作报告上下文丢失，后续 Android 硬件帧无法导入。");
    }

    private bool TryPresent(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_disposed)
        {
            Interlocked.Increment(ref _droppedFrames);
            return false;
        }

        if (frame.Resource is AndroidHardwareBufferFrameResource ahb)
            return PresentHardware(ahb);
        if (frame.Resource is SoftwareFrameResource software)
            return PresentSoftwareFrame(frame, software);

        Interlocked.Increment(ref _skippedFrames);
        return false;
    }

    private void DrainRetiredImports()
    {
        while (_retiredImports.TryDequeue(out RetainedImport retired))
            DisposeRetiredImport(retired);
    }

    private void DisposeRetiredImport(RetainedImport retired)
    {
        try
        {
            retired.Texture.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "释放 AwAUI 导入纹理失败。");
        }
        finally
        {
            retired.Owner?.Release();
        }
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
        _logger.LogWarning(failure, "Android 硬件帧无法进入待上屏槽，后续同类帧只计数不刷日志。");
    }

    private void LogImportFailure(Exception ex)
    {
        if (_importFailureLogged)
            return;
        _importFailureLogged = true;
        _logger.LogWarning(ex, "AwAUI HardwareBuffer 导入失败，硬件帧被丢弃，后续同类失败只计数不刷日志。");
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
