using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

// Win2DVideoRenderer 的呈现与绘制回调职责段（部分类，按职责拆分，编译期等价）。
// 状态、Attach/Detach 与生命周期在主文件；软件帧转换在 Software 段，硬解帧转换在 Gpu 段。
public sealed partial class Win2DVideoRenderer
{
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
}