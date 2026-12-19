using AwBitmap = AwAUI.Graphics.Bitmap;
using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 软件帧 → AwAUI 位图的 CPU 回退转换。
/// </summary>
/// <remarks>
/// <para>覆盖解码后端与 FFmpeg 软件解码交付的常见格式：BGRA32、RGBA32、NV12、YUV420P。
/// NV12 直接复用 <see cref="Nv12FrameConverter"/>；其余格式在本类实现基础转换。</para>
/// <para>YUV420P/NV12 按 BT.601 有限范围转换，性能不是目标——软件回退慢可接受，功能优先。</para>
/// </remarks>
internal static class SoftwareFrameBitmapConverter
{
    /// <summary>把软件帧转换为 RGBA8888 位图；失败时不改动目标位图。</summary>
    /// <param name="frame">外层视频帧（尺寸来源）。</param>
    /// <param name="source">软件帧资源。</param>
    /// <param name="destination">预分配的 RGBA8888 位图（尺寸须与帧一致）。</param>
    /// <returns>成功转换返回 <see langword="true"/>。</returns>
    public static bool TryConvert(VideoFrame frame, SoftwareFrameResource source, AwBitmap destination)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);

        int width = frame.Width;
        int height = frame.Height;
        if (width <= 0 || height <= 0
            || destination.Width != width || destination.Height != height
            || destination.Format != global::AwAUI.Graphics.PixelFormat.Rgba8888)
        {
            return false;
        }

        return source.Format switch
        {
            MediaPixelFormat.NV12 when frame.Format == MediaPixelFormat.NV12 =>
                Nv12FrameConverter.TryConvert(frame, destination),
            MediaPixelFormat.BGRA32 => CopyBgra(source, destination),
            MediaPixelFormat.RGBA32 => CopyRgba(source, destination),
            MediaPixelFormat.YUV420P => ConvertYuv420P(source, destination),
            _ => false,
        };
    }

    private static bool CopyBgra(SoftwareFrameResource source, AwBitmap destination)
    {
        int width = source.Width;
        int height = source.Height;
        int rowBytes = checked(width * 4);
        int stride = source.Stride > 0 ? source.Stride : rowBytes;
        if (stride < rowBytes)
            return false;

        ReadOnlySpan<byte> src = source.Data.Span;
        long required = (long)(height - 1) * stride + rowBytes;
        if (src.Length < required)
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

    private static bool CopyRgba(SoftwareFrameResource source, AwBitmap destination)
    {
        int width = source.Width;
        int height = source.Height;
        int rowBytes = checked(width * 4);
        int stride = source.Stride > 0 ? source.Stride : rowBytes;
        if (stride < rowBytes)
            return false;

        ReadOnlySpan<byte> src = source.Data.Span;
        long required = (long)(height - 1) * stride + rowBytes;
        if (src.Length < required)
            return false;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = src.Slice(y * stride, rowBytes);
            Span<byte> dst = destination.GetRow(y);
            for (int x = 0; x < width; x++)
            {
                int o = x * 4;
                dst[o] = row[o];
                dst[o + 1] = row[o + 1];
                dst[o + 2] = row[o + 2];
                dst[o + 3] = 255;
            }
        }

        destination.Invalidate();
        return true;
    }

    private static bool ConvertYuv420P(SoftwareFrameResource source, AwBitmap destination)
    {
        int width = source.Width;
        int height = source.Height;
        int stride = source.Stride > 0 ? source.Stride : width;
        // 仅支持紧凑平面布局（av_image_copy_to_buffer align=1 产出）；带行填充的平面无法从 Stride 唯一判断布局。
        if (stride != width)
            return false;

        int chromaWidth = (width + 1) / 2;
        int chromaHeight = (height + 1) / 2;
        int ySize = checked(width * height);
        int chromaSize = checked(chromaWidth * chromaHeight);
        int uOffset = ySize;
        int vOffset = ySize + chromaSize;
        ReadOnlySpan<byte> src = source.Data.Span;
        if (src.Length < ySize + chromaSize * 2)
            return false;

        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> yRow = src.Slice(y * width, width);
            ReadOnlySpan<byte> uRow = src.Slice(uOffset + (y / 2) * chromaWidth, chromaWidth);
            ReadOnlySpan<byte> vRow = src.Slice(vOffset + (y / 2) * chromaWidth, chromaWidth);
            Span<byte> dst = destination.GetRow(y);
            for (int x = 0; x < width; x++)
            {
                int c = yRow[x] - 16;
                int d = uRow[x / 2] - 128;
                int e = vRow[x / 2] - 128;
                int r = (298 * c + 409 * e + 128) >> 8;
                int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                int b = (298 * c + 516 * d + 128) >> 8;
                int o = x * 4;
                dst[o] = (byte)Math.Clamp(r, 0, 255);
                dst[o + 1] = (byte)Math.Clamp(g, 0, 255);
                dst[o + 2] = (byte)Math.Clamp(b, 0, 255);
                dst[o + 3] = 255;
            }
        }

        destination.Invalidate();
        return true;
    }
}
