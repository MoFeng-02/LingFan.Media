namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 软件 NV12 视频帧转 AwAUI 位图（CPU 回退路径）。
/// </summary>
/// <remarks>
/// <para>输入为交错 NV12（Y 平面 + UV 平面），输出为 RGBA8888 预乘等价位图（alpha 恒为 255）。
/// 色度按 BT.601 有限范围（16~235）换算；像素写入目标位图后递增其内容版本，
/// 使 AwAUI 渲染后端的位图/纹理缓存失效。</para>
/// <para>纯托管计算、同步、无额外分配（像素直接写入目标位图非托管缓冲）。</para>
/// </remarks>
public static class Nv12FrameConverter
{
    /// <summary>把 NV12 软件视频帧转换并写入预分配的 RGBA8888 位图。</summary>
    /// <param name="frame">源视频帧（须为 <see cref="SoftwareFrameResource"/> 且格式为 NV12）。</param>
    /// <param name="destination">目标位图（尺寸须与帧一致，格式须为 RGBA8888）。</param>
    /// <returns>成功写入返回 <see langword="true"/>；格式/尺寸不匹配或数据不足返回 <see langword="false"/>（不修改位图内容）。</returns>
    public static bool TryConvert(VideoFrame frame, Bitmap destination)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(destination);

        if (frame.Resource is not SoftwareFrameResource sw || frame.Format != MediaPixelFormat.NV12)
            return false;

        int width = frame.Width;
        int height = frame.Height;
        if (width <= 0 || height <= 0
            || destination.Width != width || destination.Height != height
            || destination.Format != global::AwAUI.Graphics.PixelFormat.Rgba8888)
            return false;

        int stride = sw.Stride > 0 ? sw.Stride : width;
        ReadOnlySpan<byte> src = sw.Data.Span;
        long requiredBytes = (long)stride * height + (long)stride * ((height + 1) / 2);
        if (stride < width || src.Length < requiredBytes)
            return false;

        int uvOffset = stride * height;
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> yRow = src.Slice(y * stride, width);
            ReadOnlySpan<byte> uvRow = src.Slice(uvOffset + (y / 2) * stride, stride);
            Span<byte> dst = destination.GetRow(y);
            for (int x = 0; x < width; x++)
            {
                int c = yRow[x] - 16;
                int uvIndex = x & ~1;
                int d = uvRow[uvIndex] - 128;
                int e = uvRow[uvIndex + 1] - 128;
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
