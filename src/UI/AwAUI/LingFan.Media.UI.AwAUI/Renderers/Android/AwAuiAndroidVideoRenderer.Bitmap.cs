using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;

namespace LingFan.Media.UI.AwAUI;

// CPU 位图回退路径：软件帧（NV12/YUV420P/BGRA32/RGBA32）→ RGBA8888 位图。
// 位图经 GpuSurface.PresentSoftwareFallback 发布；被新帧替换的位图排入延迟释放队列，
// 只在 UI 线程的帧节拍开始处释放，避免渲染线程（含并行分带）读到已释放的像素。
public sealed partial class AwAuiAndroidVideoRenderer
{
    /// <summary>处理一帧软件帧：CPU 转 RGBA8888 位图后经 PresentSoftwareFallback 发布。</summary>
    private bool PresentSoftwareFrame(VideoFrame frame, SoftwareFrameResource software)
    {
        Interlocked.Increment(ref _softwareFramesSeen);
        int width = frame.Width;
        int height = frame.Height;
        if (width <= 0 || height <= 0)
        {
            Interlocked.Increment(ref _skippedFrames);
            Interlocked.Increment(ref _bitmapDecodeFailures);
            LogBitmapDecodeFailure($"软件帧尺寸无效（{width}x{height}）。");
            return false;
        }

        var bitmap = new Bitmap(new PixelSize(width, height));
        bool converted;
        try
        {
            converted = SoftwareFrameBitmapConverter.TryConvert(frame, software, bitmap);
        }
        catch (Exception ex)
        {
            bitmap.Dispose();
            Interlocked.Increment(ref _skippedFrames);
            Interlocked.Increment(ref _bitmapDecodeFailures);
            LogBitmapDecodeFailure($"软件帧转换异常：{ex.GetType().Name}: {ex.Message}", ex);
            return false;
        }

        if (!converted)
        {
            bitmap.Dispose();
            Interlocked.Increment(ref _skippedFrames);
            Interlocked.Increment(ref _bitmapDecodeFailures);
            LogBitmapDecodeFailure($"不支持的软件帧格式 {software.Format}（{width}x{height}）。");
            return false;
        }

        return PublishBitmap(bitmap);
    }

    /// <summary>把位图交给 GpuSurface 的软件回退槽；被替换的位图排入 UI 线程延迟释放队列。</summary>
    private bool PublishBitmap(Bitmap bitmap)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                bitmap.Dispose();
                return false;
            }

            if (_currentHardware is { } old)
            {
                _currentHardware = null;
                AndroidHardwareBufferFrameResource? owner = _currentHardwareOwner;
                _currentHardwareOwner = null;
                // PresentSoftwareFallback 会沿用上一帧的 Texture；FrameRecorder 优先采样有效纹理而忽略位图。
                // 因此切到位图路径前必须 Clear 断开旧纹理，再把旧纹理排入 UI 线程的延迟释放队列。
                _surface.Clear();
                _retiredImports.Enqueue(new RetainedImport(old, owner));
            }

            _surface.PresentSoftwareFallback(bitmap);
            Interlocked.Increment(ref _bitmapPresented);
            if (_latestBitmap is { } previous)
                _retiredBitmaps.Enqueue(previous);
            _latestBitmap = bitmap;
        }

        return true;
    }

    /// <summary>UI 线程：释放已被新帧替换的位图；调用时上一帧的渲染已完成。</summary>
    private void DrainRetiredBitmaps()
    {
        List<Bitmap>? retired = null;
        lock (_gate)
        {
            while (_retiredBitmaps.Count > 0)
                (retired ??= new List<Bitmap>()).Add(_retiredBitmaps.Dequeue());
        }

        if (retired is null)
            return;
        foreach (Bitmap bitmap in retired)
            bitmap.Dispose();
    }
}
