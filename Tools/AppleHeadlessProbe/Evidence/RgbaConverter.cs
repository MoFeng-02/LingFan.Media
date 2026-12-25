using LingFan.Media.Abstractions;

namespace AppleHeadlessProbe.Evidence;

/// <summary>
/// CPU 软帧 -> RGBA32 转换（帧录制与像素统计共用的唯一转换点）。
/// </summary>
/// <remarks>
/// 支持 Apple 后端实际产出的 NV12 / BGRA32，以及探针家族常见的 YUV420P / NV21 / RGBA32。
/// YUV->RGB 用 BT.601 limited-range 整数近似（与 <see cref="ProbeShared.FrameDumper"/> 落盘口径一致）：
/// 录像与统计仅供「画面是否正常」判断，不作色彩基准。
/// </remarks>
internal static class RgbaConverter
{
    /// <summary>把软帧像素转 RGBA32；不支持的格式返回 null（调用方跳过，不抛）。</summary>
    /// <param name="frame">CPU 软帧资源（只读借用）。</param>
    /// <returns>RGBA32 像素数组（长度 = 宽x高x4）；格式不支持时为 null。</returns>
    public static byte[]? ToRgba(ISoftwareFrameResource frame)
    {
        int w = frame.Width, h = frame.Height;
        if (w <= 0 || h <= 0) return null;
        var span = frame.ReadOnlyData.Span;
        var rgba = new byte[w * h * 4];
        switch (frame.Format)
        {
            case PixelFormat.NV12:
                if (span.Length < w * h * 3 / 2) return null;
                SemiPlanar(span, w, h, rgba, nv21: false);
                return rgba;
            case PixelFormat.NV21:
                if (span.Length < w * h * 3 / 2) return null;
                SemiPlanar(span, w, h, rgba, nv21: true);
                return rgba;
            case PixelFormat.YUV420P:
                if (span.Length < w * h * 3 / 2) return null;
                Planar(span, w, h, rgba);
                return rgba;
            case PixelFormat.BGRA32:
                if (span.Length < w * h * 4) return null;
                for (int i = 0; i < w * h; i++)
                {
                    rgba[i * 4] = span[i * 4 + 2];
                    rgba[i * 4 + 1] = span[i * 4 + 1];
                    rgba[i * 4 + 2] = span[i * 4];
                    rgba[i * 4 + 3] = 255;
                }
                return rgba;
            case PixelFormat.RGBA32:
                if (span.Length < w * h * 4) return null;
                span.Slice(0, w * h * 4).CopyTo(rgba);
                return rgba;
            default:
                return null;
        }
    }

    /// <summary>BGRA32 -> RGBA32 通道重排（GPU 回读结果统一为 BGRA 契约口径）。</summary>
    /// <param name="bgra">BGRA32 像素。</param>
    /// <param name="pixels">像素数。</param>
    /// <returns>RGBA32 像素数组。</returns>
    public static byte[] BgraToRgba(ReadOnlySpan<byte> bgra, int pixels)
    {
        var rgba = new byte[pixels * 4];
        for (int i = 0; i < pixels; i++)
        {
            rgba[i * 4] = bgra[i * 4 + 2];
            rgba[i * 4 + 1] = bgra[i * 4 + 1];
            rgba[i * 4 + 2] = bgra[i * 4];
            rgba[i * 4 + 3] = 255;
        }
        return rgba;
    }

    private static void SemiPlanar(ReadOnlySpan<byte> nv, int w, int h, byte[] rgba, bool nv21)
    {
        int ySize = w * h;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int yi = y * w + x;
                int ui = ySize + (y / 2) * w + (x / 2) * 2;
                int Y = nv[yi], U = nv[ui], V = nv[ui + 1];
                if (nv21) (U, V) = (V, U);
                WriteYuv(rgba, yi, Y, U, V);
            }
        }
    }

    private static void Planar(ReadOnlySpan<byte> data, int w, int h, byte[] rgba)
    {
        int ySize = w * h, uvSize = ySize / 4, halfW = w / 2;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int pi = y * w + x;
                int ci = (y / 2) * halfW + (x / 2);
                WriteYuv(rgba, pi, data[pi], data[ySize + ci], data[ySize + uvSize + ci]);
            }
        }
    }

    private static void WriteYuv(byte[] rgba, int pixel, int Y, int U, int V)
    {
        int c = Y - 16, d = U - 128, e = V - 128;
        int o = pixel * 4;
        rgba[o] = Clamp((298 * c + 409 * e + 128) >> 8);
        rgba[o + 1] = Clamp((298 * c - 100 * d - 208 * e + 128) >> 8);
        rgba[o + 2] = Clamp((298 * c + 516 * d + 128) >> 8);
        rgba[o + 3] = 255;
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}