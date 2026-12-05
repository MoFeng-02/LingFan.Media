using LingFan.Media.Abstractions;

namespace LingFan.Media.Video.Tests.Fakes;

/// <summary>
/// 按已知像素值构造软件帧，供处理器用例使用。
/// </summary>
/// <remarks>
/// 这里只做「把已知像素按格式写进字节」这种机械拼装，不复用被测的缩放与转换实现——
/// 若用被测代码生成输入，转换与还原一起错时用例仍然绿，那就白测了。
/// </remarks>
internal static class FrameFactory
{
    /// <summary>按每像素字节数构造一帧，像素值由回调决定。</summary>
    public static VideoFrame Create(
        int width,
        int height,
        PixelFormat format,
        Func<int, int, byte[]> pixelFactory,
        TimeSpan? timestamp = null,
        TimeSpan? duration = null,
        bool keyFrame = true)
    {
        int bpp = BytesPerPixel(format);
        var data = new byte[width * height * bpp];
        int stride = width * bpp;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var pixel = pixelFactory(x, y);
                Buffer.BlockCopy(pixel, 0, data, (y * stride) + (x * bpp), bpp);
            }
        }

        var resource = new SoftwareFrameResource(width, height, format, data);
        return new VideoFrame(
            width,
            height,
            format,
            resource,
            timestamp ?? TimeSpan.Zero,
            duration ?? TimeSpan.FromMilliseconds(33),
            keyFrame);
    }

    /// <summary>构造一帧纯色图，所有像素使用同一组分量。</summary>
    public static VideoFrame Solid(
        int width,
        int height,
        PixelFormat format,
        byte b,
        byte g,
        byte r,
        byte a = 255) =>
        Create(width, height, format, (_, _) => [b, g, r, a]);

    /// <summary>取回帧的可写字节视图。</summary>
    public static Span<byte> Bytes(VideoFrame frame) =>
        ((SoftwareFrameResource)frame.Resource!).Data.Span;

    /// <summary>读取指定像素的分量（按 BGRA 顺序返回前 bpp 个字节）。</summary>
    public static byte[] Pixel(VideoFrame frame, int x, int y)
    {
        int bpp = BytesPerPixel(frame.Format);
        var data = Bytes(frame);
        var pixel = new byte[bpp];
        data.Slice(((y * frame.Width) + x) * bpp, bpp).CopyTo(pixel);
        return pixel;
    }

    /// <summary>像素格式的每像素字节数，与生产侧口径一致。</summary>
    public static int BytesPerPixel(PixelFormat format) => format switch
    {
        PixelFormat.BGRA32 => 4,
        PixelFormat.RGBA32 => 4,
        PixelFormat.RGB24 => 3,
        _ => 4,
    };
}
