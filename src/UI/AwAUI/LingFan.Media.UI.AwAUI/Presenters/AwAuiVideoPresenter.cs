using System.Threading;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// LingFan 软件视频帧到 AwAUI <see cref="GpuSurface"/> 的 CPU 回退呈现器。
/// </summary>
/// <remarks>
/// <para><b>职责</b>：把播放器事件线程交付的 <see cref="VideoFrame"/> 转成 AwAUI 位图，
/// 经 <see cref="GpuSurface.PresentSoftwareFallback"/> 发布为最新帧；宿主把
/// <see cref="Surface"/> 绑到 AwAUI <c>GpuViewport</c> 即可完成合成呈现（可叠 UI、圆角、object-fit）。</para>
/// <para><b>线程安全</b>：<see cref="TryPresent"/> 可在播放器/管线线程调用；<see cref="GpuSurface"/>
/// 采用 Mailbox 语义，AwAUI 渲染线程读取最新帧，二者无需调用方额外同步。</para>
/// <para><b>位图生命周期</b>：每帧新建位图并经 Mailbox 发布；被新帧替换的位图进入延迟释放队列，
/// 只在 UI 线程的下一帧节拍（<see cref="OnRenderTick"/>）开始时释放，此时上一帧渲染已经结束，
/// 渲染线程不会读到已释放的像素。宿主须在视口渲染节拍回调中调用 <see cref="OnRenderTick"/>
/// （<c>VideoView</c> 已自动接线）。</para>
/// <para><b>所有权</b>：不接管 <see cref="VideoFrame"/>，不释放帧；由调用方/播放器归还帧池。</para>
/// </remarks>
public sealed partial class AwAuiVideoPresenter : IAwAuiVideoRenderer, IAwAuiVideoStats
{
    private readonly object _gate = new();
    private readonly GpuSurface _surface = new();
    private readonly Queue<Bitmap> _retired = new();
    private Bitmap? _latestBitmap;
    private long _presentedFrames;
    private long _skippedFrames;
    private bool _disposed;

    /// <summary>绑到 AwAUI <c>GpuViewport.Surface</c> 的外部表面（由本呈现器持有并负责释放）。</summary>
    public GpuSurface Surface => _surface;

    /// <summary>已成功转换并发布的帧数（单调递增，线程安全）。</summary>
    public long PresentedFrames => Interlocked.Read(ref _presentedFrames);

    /// <summary>因不支持的帧格式/资源或已释放而跳过的帧数（线程安全）。</summary>
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    /// <summary>转换并发布一帧视频到 <see cref="Surface"/>。</summary>
    /// <param name="frame">视频帧（软件 NV12 资源）；所有权仍归调用方。</param>
    /// <returns>成功发布返回 <see langword="true"/>；不支持的帧或呈现器已释放返回 <see langword="false"/>。</returns>
    public bool TryPresent(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        lock (_gate)
        {
            if (_disposed)
                return false;

            if (frame.Resource is SoftwareFrameResource)
                Interlocked.Increment(ref _softwareFramesSeen);

            if (frame.Resource is not SoftwareFrameResource || frame.Format != MediaPixelFormat.NV12
                || frame.Width <= 0 || frame.Height <= 0)
            {
                Interlocked.Increment(ref _skippedFrames);
                return false;
            }

            var bitmap = new Bitmap(new PixelSize(frame.Width, frame.Height));
            if (!Nv12FrameConverter.TryConvert(frame, bitmap))
            {
                bitmap.Dispose();
                Interlocked.Increment(ref _bitmapDecodeFailures);
                Interlocked.Increment(ref _skippedFrames);
                return false;
            }

            _surface.PresentSoftwareFallback(bitmap);
            Interlocked.Increment(ref _presentedFrames);

            if (_latestBitmap is { } previous)
                _retired.Enqueue(previous);
            _latestBitmap = bitmap;
            return true;
        }
    }

    /// <summary>UI 线程：释放已被新帧替换的位图；调用时上一帧的渲染已完成。</summary>
    private void DrainRetiredBitmaps()
    {
        List<Bitmap>? retired = null;
        lock (_gate)
        {
            while (_retired.Count > 0)
                (retired ??= new List<Bitmap>()).Add(_retired.Dequeue());
        }

        if (retired is null)
            return;
        foreach (Bitmap bitmap in retired)
            bitmap.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _attached = false;
            _surface.Dispose();
            if (_latestBitmap is { } latest)
            {
                _latestBitmap = null;
                latest.Dispose();
            }
            while (_retired.Count > 0)
                _retired.Dequeue().Dispose();
        }
    }
}
