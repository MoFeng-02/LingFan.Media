using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.AwAUI;

// CPU 位图回退路径：软件帧（NV12/YUV420P/BGRA32/RGBA32）与无 GPU 互操作/导出失败时的硬解回读帧。
// 位图经 GpuSurface.PresentSoftwareFallback 发布；被新帧替换的位图排入延迟释放队列，
// 只在 UI 线程的帧节拍开始处释放，避免渲染线程（含并行分带）读到已释放的像素。
public sealed partial class AwAuiWindowsVideoRenderer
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

    /// <summary>无 GPU 导入路径时，用 <see cref="IGpuTextureResource.ReadbackToCpu"/> 回读并发布为位图。</summary>
    private bool PresentGpuReadback(IGpuTextureResource gpu, int width, int height)
    {
        Interlocked.Increment(ref _cpuReadbackFrames);
        GpuTextureReadback? readback;
        try
        {
            readback = gpu.ReadbackToCpu();
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _skippedFrames);
            Interlocked.Increment(ref _bitmapDecodeFailures);
            LogBitmapDecodeFailure(
                $"硬解帧 CPU 回读失败（第 {Interlocked.Read(ref _hardwareFramesSeen)} 帧）：{ex.GetType().Name}: {ex.Message}",
                ex);
            return false;
        }

        using (readback)
        {
            int w = readback.Width;
            int h = readback.Height;
            if (w <= 0 || h <= 0 || width <= 0 || height <= 0)
            {
                Interlocked.Increment(ref _skippedFrames);
                return false;
            }

            var bitmap = new Bitmap(new PixelSize(w, h));
            if (!CopyReadbackToBitmap(readback, bitmap))
            {
                bitmap.Dispose();
                Interlocked.Increment(ref _skippedFrames);
                Interlocked.Increment(ref _bitmapDecodeFailures);
                LogBitmapDecodeFailure($"CPU 回读结果格式/行距不可用（{readback.Format}, stride={readback.Stride}, {w}x{h}）。");
                return false;
            }

            return PublishBitmap(bitmap);
        }
    }

    private static bool CopyReadbackToBitmap(GpuTextureReadback readback, Bitmap destination)
    {
        if (readback.Format != MediaPixelFormat.BGRA32)
            return false;

        int width = readback.Width;
        int height = readback.Height;
        int rowBytes = checked(width * 4);
        int stride = readback.Stride;
        if (stride < rowBytes)
            return false;

        ReadOnlySpan<byte> src = readback.Data.Span;
        if (src.Length < (long)(height - 1) * stride + rowBytes)
            return false;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = src.Slice(y * stride, rowBytes);
            Span<byte> dst = destination.GetRow(y);
            for (int x = 0; x < width; x++)
            {
                int o = x * 4;
                dst[o] = row[o + 2];
                dst[o + 1] = row[o + 1];
                dst[o + 2] = row[o];
                dst[o + 3] = 255;
            }
        }

        destination.Invalidate();
        return true;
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
                // PresentSoftwareFallback 会沿用上一帧的 Texture；FrameRecorder 优先采样有效纹理而忽略位图。
                // 因此切到位图路径前必须 Clear 断开旧纹理，再把旧纹理排入 UI 线程的延迟释放队列。
                _surface.Clear();
                _retiredImported.Enqueue(old);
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
