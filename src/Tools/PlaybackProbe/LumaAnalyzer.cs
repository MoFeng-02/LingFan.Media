using LingFan.Media.Abstractions;

namespace PlaybackProbe;

/// <summary>
/// 单帧平均亮度计算（0-255）。
/// </summary>
/// <remarks>
/// <para><b>YUV 格式直接取 Y 平面</b>——Y 分量本身就是亮度，不需要任何色彩空间转换，
/// 这也是解码器最常见的输出格式（YUV420P / NV12 / NV21 的 Y 平面都在数据起始处，
/// 长度为 width x height，与 chroma 布局无关）。</para>
/// <para>打包格式（BGRA32 / RGBA32 / RGB24）按 BT.601 权重 Y = 0.299R + 0.587G + 0.114B 加权。</para>
/// <para>按 stride 逐行取像素：零拷贝路径的原生 buffer 常有对齐填充，行宽可能大于
/// <c>width x 每像素字节数</c>，忽略 stride 会算出横向错位的错误结果。</para>
/// <para>10bit 格式（P010 / YUV420P10）的样本是高字节对齐的 16bit，此处不做降位换算，返回 NaN。</para>
/// <para>大帧按每 8 像素抽样：够统计平均亮度，又不拖慢 Fastest 吞吐。</para>
/// </remarks>
internal static class LumaAnalyzer
{
    /// <summary>
    /// 计算一帧的平均亮度。
    /// </summary>
    /// <param name="pixels">像素数据。</param>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="stride">行字节数（0 表示紧凑布局）。</param>
    /// <returns>平均亮度；格式不支持时返回 <see cref="double.NaN"/>。</returns>
    public static double AverageLuma(ReadOnlySpan<byte> pixels, int width, int height, PixelFormat format, int stride)
    {
        if (width <= 0 || height <= 0) return double.NaN;

        // YUV 平面格式：Y 平面即亮度，直接读。
        bool yuvLuma = format is PixelFormat.YUV420P or PixelFormat.YUV422P or PixelFormat.YUV444P
                              or PixelFormat.NV12 or PixelFormat.NV21;
        if (yuvLuma)
        {
            int yStride = stride > 0 ? stride : width;
            if (yStride < width) return double.NaN;
            if (pixels.Length < (long)yStride * (height - 1) + width) return double.NaN;

            long ySum = 0, yCount = 0;
            for (int y = 0; y < height; y++)
            {
                var row = pixels.Slice(y * yStride, width);
                for (int x = 0; x < width; x += 8) { ySum += row[x]; yCount++; }
            }
            return yCount == 0 ? double.NaN : (double)ySum / yCount;
        }

        int bpp = format switch
        {
            PixelFormat.BGRA32 or PixelFormat.RGBA32 => 4,
            PixelFormat.RGB24 => 3,
            _ => 0,
        };
        if (bpp == 0) return double.NaN;

        int rowBytes = width * bpp;
        int srcStride = stride > 0 ? stride : rowBytes;
        if (srcStride < rowBytes) return double.NaN;
        if (pixels.Length < (long)srcStride * (height - 1) + rowBytes) return double.NaN;

        long sum = 0, count = 0;
        for (int y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * srcStride, rowBytes);
            for (int x = 0; x < width; x += 8)
            {
                int i = x * bpp;
                int r, g, b;
                if (format == PixelFormat.RGB24) { r = row[i]; g = row[i + 1]; b = row[i + 2]; }
                else if (format == PixelFormat.RGBA32) { r = row[i]; g = row[i + 1]; b = row[i + 2]; }
                else { b = row[i]; g = row[i + 1]; r = row[i + 2]; }
                sum += (299 * r + 587 * g + 114 * b) / 1000;
                count++;
            }
        }
        return count == 0 ? double.NaN : (double)sum / count;
    }
}
