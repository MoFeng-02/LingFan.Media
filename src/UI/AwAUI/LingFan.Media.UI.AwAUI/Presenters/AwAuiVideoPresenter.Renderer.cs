using AwAUI.Graphics.Interop;
using AwAUI.UI;

namespace LingFan.Media.UI.AwAUI;

// 跨平台 CPU 渲染器段：把既有软件呈现器接入 IVideoRenderer / IAwAuiVideoRenderer，
// 让 VideoView 在无 D3D11 的平台上也能通过同一套 DI 与视口回调上屏。
public sealed partial class AwAuiVideoPresenter
{
    private static readonly TimeSpan s_presentationLatency = TimeSpan.FromMilliseconds(16);

    private long _softwareFramesSeen;
    private long _droppedFrames;
    private long _bitmapDecodeFailures;
    private volatile bool _attached;

    /// <inheritdoc/>
    public TimeSpan PresentationLatency => s_presentationLatency;

    /// <inheritdoc/>
    public bool IsGpuInteropActive => false;

    /// <inheritdoc/>
    public void Attach(IRenderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _attached = true;
    }

    /// <inheritdoc/>
    public void Detach()
    {
        _attached = false;
    }

    /// <inheritdoc/>
    /// <remarks>未附加到视图或已释放时丢弃帧并累计 <see cref="IAwAuiVideoStats.DroppedFrames"/>。</remarks>
    public void Present(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!_attached || _disposed)
        {
            Interlocked.Increment(ref _droppedFrames);
            return;
        }

        _ = TryPresent(frame);
    }

    /// <inheritdoc/>
    public void Clear()
    {
        List<Bitmap>? bitmaps = null;
        lock (_gate)
        {
            if (_disposed)
                return;
            _surface.Clear();
            if (_latestBitmap is { } latest)
            {
                (bitmaps ??= new List<Bitmap>()).Add(latest);
                _latestBitmap = null;
            }
            while (_retired.Count > 0)
                (bitmaps ??= new List<Bitmap>()).Add(_retired.Dequeue());
        }

        if (bitmaps is null)
            return;
        foreach (Bitmap bitmap in bitmaps)
            bitmap.Dispose();
    }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public Task<bool> WaitForInteropAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
            return Task.FromCanceled<bool>(ct);
        _ = timeout;
        return Task.FromResult(false);
    }

    /// <inheritdoc/>
    public void OnInteropReady(GpuViewportReadyEventArgs args)
    {
        _ = args;
    }

    /// <inheritdoc/>
    public void OnRenderTick(GpuViewportFrameEventArgs args)
    {
        _ = args;
        DrainRetiredBitmaps();
    }

    /// <inheritdoc/>
    public void OnContextLost()
    {
    }

    long IAwAuiVideoStats.HardwareFramesSeen => 0;

    long IAwAuiVideoStats.SoftwareFramesSeen => Interlocked.Read(ref _softwareFramesSeen);

    long IAwAuiVideoStats.HardwareExported => 0;

    long IAwAuiVideoStats.GpuImportedPresented => 0;

    long IAwAuiVideoStats.BitmapPresented => PresentedFrames;

    long IAwAuiVideoStats.CpuReadbackFrames => 0;

    long IAwAuiVideoStats.DroppedFrames => Interlocked.Read(ref _droppedFrames);

    long IAwAuiVideoStats.ImportFailures => 0;

    long IAwAuiVideoStats.BitmapDecodeFailures => Interlocked.Read(ref _bitmapDecodeFailures);

    long IAwAuiVideoStats.HardwareExportFailures => 0;

    long IAwAuiVideoStats.PendingDroppedFrames => 0;

    long IAwAuiVideoStats.ContextLostCount => 0;
}
