namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>
/// 合成帧构造：渲染器是被测对象，帧只是输入——用公开契约自造已知内容的帧，无需解码后端。
/// </summary>
internal static class SyntheticFrames
{
    /// <summary>构造纯色 BGRA32 帧。</summary>
    /// <param name="width">帧宽。</param>
    /// <param name="height">帧高。</param>
    /// <param name="b">蓝通道。</param>
    /// <param name="g">绿通道。</param>
    /// <param name="r">红通道。</param>
    public static VideoFrame SolidBgra32(int width, int height, byte b, byte g, byte r)
    {
        byte[] data = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            data[i * 4] = b;
            data[i * 4 + 1] = g;
            data[i * 4 + 2] = r;
            data[i * 4 + 3] = 255;
        }
        return Wrap(width, height, PixelFormat.BGRA32, data);
    }

    /// <summary>构造单色 YUV420P 帧（三平面各自均匀；宽高须为偶数）。</summary>
    /// <param name="width">帧宽（偶数）。</param>
    /// <param name="height">帧高（偶数）。</param>
    /// <param name="y">亮度。</param>
    /// <param name="u">色度 U。</param>
    /// <param name="v">色度 V。</param>
    public static VideoFrame UniformYuv420p(int width, int height, byte y, byte u, byte v)
    {
        int lumaSize = width * height;
        int chromaSize = lumaSize / 4;
        byte[] data = new byte[lumaSize + chromaSize * 2];
        Array.Fill(data, y, 0, lumaSize);
        Array.Fill(data, u, lumaSize, chromaSize);
        Array.Fill(data, v, lumaSize + chromaSize, chromaSize);
        return Wrap(width, height, PixelFormat.YUV420P, data);
    }

    /// <summary>构造单色 NV12 帧（Y 平面 + UV 交错；宽高须为偶数）。</summary>
    /// <param name="width">帧宽（偶数）。</param>
    /// <param name="height">帧高（偶数）。</param>
    /// <param name="y">亮度。</param>
    /// <param name="u">色度 U。</param>
    /// <param name="v">色度 V。</param>
    public static VideoFrame UniformNv12(int width, int height, byte y, byte u, byte v)
    {
        int lumaSize = width * height;
        byte[] data = new byte[lumaSize * 3 / 2];
        Array.Fill(data, y, 0, lumaSize);
        for (int i = 0; i < lumaSize / 2; i += 2)
        {
            data[lumaSize + i] = u;
            data[lumaSize + i + 1] = v;
        }
        return Wrap(width, height, PixelFormat.NV12, data);
    }

    private static VideoFrame Wrap(int width, int height, PixelFormat format, byte[] data)
    {
        var resource = new SoftwareFrameResource(width, height, format, data);
        return new VideoFrame(width, height, format, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), keyFrame: true);
    }
}
