using LingFan.Media.Abstractions;

namespace LingFan.Media.Maui.Platforms.Windows.Presenters;

// Win2DVideoRenderer 的骨架段：状态、Attach/Detach、Clear、Present 与绘制回调。
// 软件帧转换在 Software 段，硬解帧转换在 Gpu 段。
/// <summary>
/// 基于 Win2D 的视频渲染器：把帧画进 MAUI 控件自己那块 <c>CanvasControl</c> 上，
/// 全程在 GPU 内合成，不创建子窗口、不挖孔。
/// </summary>
/// <remarks>
/// <para><b>为什么这条路径是「无空域」</b>：<c>CanvasControl</c> 的渲染目标是 <c>SurfaceImageSource</c>，
/// 由 XAML 合成器直接合成。视频像素就是这块表面上的普通绘制内容，
/// 因此任何 XAML 元素（按钮、字幕、遮罩）都能正常叠在视频上方或下方——
/// 这正是 <c>SwapChainPanel</c>（独立合成表面）做不到的。</para>
/// <para><b>零拷贝程度（诚实边界）</b>：</para>
/// <para>- 硬解帧（<see cref="IGpuTextureResource"/>，D3D11 NV12）：解码纹理经
/// <c>VideoProcessorBlt</c> 在 GPU 内转成 BGRA（一次 GPU blit，无 CPU 回读），
/// 再经 <c>CreateBitmapFromDxgiSurface</c> 零拷贝包成 D2D 位图后绘制。
/// 即「零 CPU 拷贝 + 两次 GPU 内合成」，不是纯零拷贝。</para>
/// <para>- 软件帧（<see cref="SoftwareFrameResource"/>）：像素必须从 CPU 内存上传到 GPU 纹理，
/// 这是物理上不可避免的一次上传。</para>
/// <para><b>线程模型</b>：<see cref="Present"/> 在管线线程执行，只做 GPU/内存层面的转换，
/// 产出一个「待绘制」对象；所有 Win2D 对象（位图、绘制会话）只在 UI 线程的
/// <c>CanvasControl.Draw</c> 回调里创建和释放。这样既满足契约「Present 返回前完成 GPU 提交」，
/// 又不违反 Win2D 对 UI 线程的要求。</para>
/// <para><b>失败自报</b>：连续失败达阈值即触发 <see cref="IRendererHealth.Unhealthy"/>，
/// 由控件拉黑本工厂并回退到下一个渲染器——不静默降级。</para>
/// <para>AOT 兼容：sealed、无反射、无动态类型。</para>
/// </remarks>
public sealed partial class Win2DVideoRenderer : IVideoRenderer, IRendererHealth
{
    /// <summary>连续失败达到此值即自报不健康。</summary>
    private const int FailureThreshold = 10;

    /// <summary>单帧呈现的显示延迟（一个 60Hz 刷新周期）。</summary>
    private static readonly TimeSpan PresentLatency = TimeSpan.FromMilliseconds(16);

    private readonly ILogger? _logger;
    private readonly IGpuDeviceContext? _gpuContext;
    private readonly object _gate = new();

    // 待绘制对象：由 Present（管线线程）写入，由 Draw（UI 线程）取走并清空。
    private PendingFrame? _pending;
    private IMauiRenderSurface? _surface;
    private Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl? _canvas;
    private BgraGpuConverter? _gpuConverter;
    private bool _attached;
    private bool _disposed;
    private int _consecutiveFailures;
    private long _presentedFrames;
    private long _droppedFrames;
    private long _gpuFrames;
    private long _cpuFrames;

    /// <summary>
    /// 初始化 <see cref="Win2DVideoRenderer"/> 的新实例。
    /// </summary>
    /// <param name="logger">日志（可为 null）。</param>
    /// <param name="gpuContext">
    /// 共享 GPU 设备上下文（可为 null：表示宿主没有注册 GPU 设备，此时只有软件帧可渲染）。
    /// </param>
    public Win2DVideoRenderer(ILogger? logger, IGpuDeviceContext? gpuContext = null)
    {
        _logger = logger;
        _gpuContext = gpuContext;
    }

    /// <inheritdoc/>
    public event Action? Unhealthy;

    /// <inheritdoc/>
    public TimeSpan PresentationLatency => PresentLatency;

    /// <summary>已成功上屏的帧数（诊断用）。</summary>
    public long PresentedFrames => Interlocked.Read(ref _presentedFrames);

    /// <summary>因管线拥塞被丢弃的帧数（诊断用）。</summary>
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    /// <inheritdoc/>
    /// <remarks>
    /// <para>只接受 MAUI 宿主表面（<see cref="IMauiRenderSurface"/>）且其画布是 Win2D <c>CanvasControl</c>。
    /// 其它宿主一律抛 <see cref="NotSupportedException"/>——契约要求平台不支持必须显式拒绝，
    /// 让控件回退到下一个渲染器。</para>
    /// <para><b>必须已有平台画布</b>：控件在平台视图就绪前不会调用本方法（见
    /// <c>VideoView.EnsurePresenter</c> 的前置判空），因此走到这里画布必然存在。</para>
    /// </remarks>
    public void Attach(IRenderTarget target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);

        if (target is not IMauiRenderSurface surface)
        {
            throw new NotSupportedException(
                $"Win2D 渲染器只支持 MAUI 宿主表面（IMauiRenderSurface），收到 {target.GetType().Name}。");
        }

        if (surface.Canvas is not Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl canvas)
        {
            throw new NotSupportedException(
                $"Win2D 渲染器要求画布是 CanvasControl，收到 {surface.Canvas.GetType().Name}。" +
                "（该平台的 VideoView handler 尚未提供 Win2D 画布。）");
        }

        lock (_gate)
        {
            if (_attached)
                throw new InvalidOperationException("渲染器已附加，须先 Detach。");

            _surface = surface;
            _canvas = canvas;
            _attached = true;
        }

        canvas.Draw += OnCanvasDraw;
        _logger?.LogInformation("Win2D 渲染器已附加（{W}x{H} @ {Scale:F2}x）。",
            surface.PixelWidth, surface.PixelHeight, surface.Scale);
    }

    /// <inheritdoc/>
    public void Detach()
    {
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl? canvas;
        lock (_gate)
        {
            canvas = _canvas;
            _canvas = null;
            _surface = null;
            _attached = false;
            ReleasePendingLocked();
        }

        if (canvas is not null)
        {
            canvas.Draw -= OnCanvasDraw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 清屏：丢弃待绘制帧并请求一次重绘。画布本身不清黑——重绘时没有待绘制帧即保持上一帧，
    /// 这是播放器的正常停帧行为；需要真黑屏时由控件设置背景色。
    /// </remarks>
    public void Clear()
    {
        lock (_gate)
        {
            ReleasePendingLocked();
        }

        _surface?.RequestRedraw();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>本方法在管线线程执行：只做转换与入队，不碰任何 Win2D 对象。</para>
    /// <para><b>背压</b>：待绘制槽只有一个。上一帧还没被 UI 线程取走时，
    /// 新帧直接丢弃并计数——播放场景下丢弃比排队更好（排队会让延迟持续增长）。</para>
    /// </remarks>
    public void Present(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);

        IMauiRenderSurface? surface;
        lock (_gate)
        {
            if (!_attached)
                return; // 未附加：静默忽略（Detach 与 Present 的并发是正常时序）。

            surface = _surface;
            if (_pending is not null)
            {
                Interlocked.Increment(ref _droppedFrames);
                return;
            }
        }

        if (surface is null)
            return;

        PendingFrame? pending;
        try
        {
            pending = frame.Resource switch
            {
                IGpuTextureResource gpu => ConvertGpuFrame(gpu, frame),
                SoftwareFrameResource sw => ConvertSoftwareFrame(sw, frame),
                _ => OnUnsupportedResource(frame.Resource),
            };
        }
        catch (Exception ex)
        {
            OnFailure(ex);
            return;
        }

        if (pending is null)
            return;

        bool accepted;
        lock (_gate)
        {
            // 再判一次：转换期间可能已被 Draw 取走或被 Detach 清空。
            accepted = _attached && _pending is null;
            if (accepted)
            {
                _pending = pending;
            }
        }

        if (!accepted)
        {
            pending.Dispose();
            Interlocked.Increment(ref _droppedFrames);
            return;
        }

        Interlocked.Exchange(ref _consecutiveFailures, 0);
        surface.RequestRedraw();
    }

    /// <summary>不支持的帧资源类型：记一次告警并跳过（不抛异常，避免打断管线）。</summary>
    /// <param name="resource">帧资源（可能为 null）。</param>
    /// <returns>恒为 null。</returns>
    private PendingFrame? OnUnsupportedResource(IFrameResource? resource)
    {
        _logger?.LogWarning("Win2D 渲染器不支持该帧资源类型：{Type}（本帧跳过）。",
            resource?.GetType().Name ?? "null");
        return null;
    }

    /// <summary>UI 线程绘制回调：取走待绘制帧，包成 D2D 位图并画到画布。</summary>
    /// <param name="sender">画布。</param>
    /// <param name="args">绘制参数。</param>
    private void OnCanvasDraw(
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl sender,
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasDrawEventArgs args)
    {
        PendingFrame? pending;
        lock (_gate)
        {
            pending = _pending;
            _pending = null;
        }

        if (pending is null)
        {
            // 空槽回调是正常时序（Clear/Detach 后的重绘），只在 Trace 级别留痕。
            _logger?.LogTrace("Win2D 绘制回调触发但无待绘制帧。");
            return;
        }

        try
        {
            DrawPending(args.DrawingSession, sender, pending);
            if (pending.IsGpu)
                Interlocked.Increment(ref _gpuFrames);
            else
                Interlocked.Increment(ref _cpuFrames);

            long drawn = Interlocked.Increment(ref _presentedFrames);
            // 进度日志走 Debug：正常播放不需要每 120 帧刷一行，排查时才开。
            if (_logger?.IsEnabled(LogLevel.Debug) == true && drawn % 120 == 0)
            {
                _logger.LogDebug(
                    "Win2D 上屏进度：已绘制 {Drawn} 帧（GPU 零拷贝 {Gpu}，CPU 上传 {Cpu}），丢弃 {Dropped}。",
                    drawn, Interlocked.Read(ref _gpuFrames), Interlocked.Read(ref _cpuFrames),
                    Interlocked.Read(ref _droppedFrames));
            }
            if (drawn == 1)
            {
                _logger?.LogInformation(
                    "Win2D 首帧已绘制：帧 {W}x{H}，画布 {CW:F1}x{CH:F1}，画布就绪={Ready}。",
                    pending.Width, pending.Height,
                    sender.ActualWidth, sender.ActualHeight, sender.ReadyToDraw);
            }
        }
        catch (Exception ex)
        {
            OnFailure(ex);
        }
        finally
        {
            pending.Dispose();
        }
    }

    /// <summary>失败计数与不健康上报。</summary>
    /// <param name="ex">失败异常。</param>
    private void OnFailure(Exception ex)
    {
        int failures = Interlocked.Increment(ref _consecutiveFailures);
        _logger?.LogWarning(ex, "Win2D 渲染失败（连续第 {Count} 次）。", failures);

        if (failures < FailureThreshold)
            return;

        // 单次信号：先把计数清零，保证多次失败只上报一次，由控件决定是否重建渲染器链。
        Interlocked.Exchange(ref _consecutiveFailures, 0);
        _logger?.LogError("Win2D 渲染连续失败达阈值，自报不健康。");
        Unhealthy?.Invoke();
    }

    /// <summary>释放待绘制对象（须在 <see cref="_gate"/> 内调用）。</summary>
    private void ReleasePendingLocked()
    {
        _pending?.Dispose();
        _pending = null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 无需异步初始化：GPU 设备由宿主的 <see cref="IGpuDeviceContext"/> 提供，
    /// Win2D 位图只在绘制回调里按帧创建，本类没有需要在初始化阶段建立的长期资源。
    /// </remarks>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>异步释放：无异步资源需要等待，直接走同步释放（非伪异步）。</remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Detach();

        lock (_gate)
        {
            _gpuConverter?.Dispose();
            _gpuConverter = null;
        }
    }
}
