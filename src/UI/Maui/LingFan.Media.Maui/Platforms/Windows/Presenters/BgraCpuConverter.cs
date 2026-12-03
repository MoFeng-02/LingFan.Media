using System.Buffers;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Maui.Platforms.Windows.Presenters;

/// <summary>
/// 软件帧到 BGRA32 的 CPU 转换（Win2D 软件上传路径专用）。
/// </summary>
/// <remarks>
/// <para><b>为什么在渲染器里做而不是在管线里做</b>：本仓的 <c>ColorSpaceConverter</c> 只处理
/// 「打包格式互换」（如 RGBA 到 BGRA），对平面 YUV 一律透传（见其注释「平面/YUV 等复杂转换
/// 留给 FFmpeg/GPU」）。而 Win2D 的 <c>CanvasBitmap</c> 不接受 YUV 像素格式，
/// 必须在交给 D2D 之前变成 BGRA。Avalonia 层的 <c>SkiaVideoPresenter.Yuv.cs</c> 出于同样原因
/// 自带了一份 CPU 转换——渲染器自备格式转换是本仓既有分工，不属重复实现。</para>
/// <para><b>性能定位</b>：这是兜底路径。1080p 逐像素转换在 Release 下约数毫秒，
/// 能维持播放但会占用管线线程；硬解 + GPU 采样路径（<see cref="BgraGpuConverter"/>）才是正路。</para>
/// <para><b>色度上采样</b>：采用最近邻（不插值）。4:2:0 的色度块在放大时会有可见的方块感，
/// 但这是兜底路径，且插值会成倍增加 CPU 开销；硬解路径由 VideoProcessor 做高质量上采样。</para>
/// <para>AOT 兼容：sealed、无反射、热循环用裸指针。</para>
/// </remarks>
internal static unsafe class BgraCpuConverter
{
    /// <summary>
    /// 把软件帧转换为紧凑排列的 BGRA32 缓冲（从 <see cref="ArrayPool{T}.Shared"/> 租借）。
    /// </summary>
    /// <param name="frame">软件帧资源。</param>
    /// <param name="width">输出宽。</param>
    /// <param name="height">输出高。</param>
    /// <param name="colorInfo">色彩信息（决定 YUV 转换矩阵；可为 null）。</param>
    /// <returns>池化 BGRA32 缓冲（stride = width * 4）；格式不支持时返回 null。</returns>
    public static byte[]? Convert(SoftwareFrameResource frame, int width, int height, VideoColorInfo? colorInfo)
    {
        ArgumentNullException.ThrowIfNull(frame);

        int size = width * height * 4;
        byte[] dst = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            bool ok = frame.Format switch
            {
                PixelFormat.BGRA32 => CopyBgra(frame, dst, width, height, swapRedBlue: false),
                PixelFormat.RGBA32 => CopyBgra(frame, dst, width, height, swapRedBlue: true),
                PixelFormat.NV12 => ConvertNv12(frame, dst, width, height, colorInfo, swapUv: false),
                PixelFormat.NV21 => ConvertNv12(frame, dst, width, height, colorInfo, swapUv: true),
                PixelFormat.YUV420P => ConvertYuv420P(frame, dst, width, height, colorInfo),
                _ => false,
            };

            if (ok)
                return dst;

            ArrayPool<byte>.Shared.Return(dst);
            return null;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(dst);
            throw;
        }
    }

    /// <summary>取 YUV 到 RGB 的转换系数（BT.601 / BT.709 / BT.2020 + limited / full）。</summary>
    /// <param name="colorInfo">色彩信息（可为 null：按 BT.601 全范围处理）。</param>
    /// <returns>系数集合。</returns>
    private static YuvMatrix GetMatrix(VideoColorInfo? colorInfo)
    {
        if (colorInfo is not { IsSpecified: true } ci)
            return new YuvMatrix(1f, 0, 1.402f, 0.344136f, 0.714136f, 1.772f);

        float yScale = ci.Range == ColorRange.Limited ? 1.1644f : 1f;
        int yOffset = ci.Range == ColorRange.Limited ? 16 : 0;
        return ci.Standard switch
        {
            ColorStandard.Bt709 => new YuvMatrix(yScale, yOffset, 1.5748f, 0.1873f, 0.4681f, 1.8556f),
            ColorStandard.Bt2020 => new YuvMatrix(yScale, yOffset, 1.6787f, 0.1873f, 0.6504f, 2.1418f),
            _ => new YuvMatrix(yScale, yOffset, 1.5960f, 0.3918f, 0.8130f, 2.0173f),
        };
    }

    /// <summary>打包格式复制（处理 stride 与 R/B 交换）。</summary>
    private static bool CopyBgra(SoftwareFrameResource frame, byte[] dst, int width, int height, bool swapRedBlue)
    {
        int srcStride = frame.Stride > 0 ? frame.Stride : width * 4;
        var src = frame.Data.Span;
        if (src.Length < (long)srcStride * height)
            return false;

        fixed (byte* srcBase = src)
        fixed (byte* dstBase = dst)
        {
            for (int y = 0; y < height; y++)
            {
                byte* s = srcBase + (y * srcStride);
                byte* d = dstBase + (y * width * 4);
                if (!swapRedBlue)
                {
                    Buffer.MemoryCopy(s, d, width * 4, width * 4);
                    continue;
                }

                for (int x = 0; x < width; x++)
                {
                    d[x * 4] = s[x * 4 + 2];
                    d[x * 4 + 1] = s[x * 4 + 1];
                    d[x * 4 + 2] = s[x * 4];
                    d[x * 4 + 3] = 255;
                }
            }
        }

        return true;
    }

    /// <summary>NV12 / NV21（Y 平面 + 交织 UV 平面）到 BGRA32。</summary>
    private static bool ConvertNv12(
        SoftwareFrameResource frame, byte[] dst, int width, int height, VideoColorInfo? colorInfo, bool swapUv)
    {
        int srcStride = frame.Stride > 0 ? frame.Stride : width;
        var src = frame.Data.Span;
        if (src.Length < (long)srcStride * height)
            return false;

        int ySize = srcStride * height;
        int chromaOffset = ySize;
        int chromaHeight = (height + 1) / 2;
        if (src.Length < (long)chromaOffset + (chromaHeight * srcStride))
            return false;

        var m = GetMatrix(colorInfo);
        fixed (byte* srcBase = src)
        fixed (byte* dstBase = dst)
        {
            byte* yPlane = srcBase;
            byte* uvPlane = srcBase + chromaOffset;
            for (int y = 0; y < height; y++)
            {
                byte* yRow = yPlane + (y * srcStride);
                byte* uvRow = uvPlane + ((y >> 1) * srcStride);
                byte* d = dstBase + (y * width * 4);
                for (int x = 0; x < width; x++)
                {
                    int uvIdx = (x >> 1) * 2;
                    int u = uvRow[uvIdx + (swapUv ? 1 : 0)] - 128;
                    int v = uvRow[uvIdx + (swapUv ? 0 : 1)] - 128;
                    WritePixel(d + (x * 4), yRow[x], u, v, m);
                }
            }
        }

        return true;
    }

    /// <summary>YUV420P（三个平面）到 BGRA32。</summary>
    private static bool ConvertYuv420P(
        SoftwareFrameResource frame, byte[] dst, int width, int height, VideoColorInfo? colorInfo)
    {
        int srcStride = frame.Stride > 0 ? frame.Stride : width;
        var src = frame.Data.Span;
        int chromaStride = (width + 1) / 2;
        int ySize = srcStride * height;
        int cSize = chromaStride * ((height + 1) / 2);
        if (src.Length < (long)ySize + (cSize * 2))
            return false;

        var m = GetMatrix(colorInfo);
        fixed (byte* srcBase = src)
        fixed (byte* dstBase = dst)
        {
            byte* yPlane = srcBase;
            byte* uPlane = srcBase + ySize;
            byte* vPlane = uPlane + cSize;
            for (int y = 0; y < height; y++)
            {
                byte* yRow = yPlane + (y * srcStride);
                byte* uRow = uPlane + ((y >> 1) * chromaStride);
                byte* vRow = vPlane + ((y >> 1) * chromaStride);
                byte* d = dstBase + (y * width * 4);
                for (int x = 0; x < width; x++)
                {
                    int u = uRow[x >> 1] - 128;
                    int v = vRow[x >> 1] - 128;
                    WritePixel(d + (x * 4), yRow[x], u, v, m);
                }
            }
        }

        return true;
    }

    /// <summary>写一个 BGRA 像素（BT 矩阵 + 饱和到 0..255）。</summary>
    private static void WritePixel(byte* p, int y, int u, int v, in YuvMatrix m)
    {
        float yy = (y - m.YOffset) * m.YScale;
        p[0] = Clamp(yy + (m.Kr * v));
        p[1] = Clamp(yy - (m.KgU * u) - (m.KgV * v));
        p[2] = Clamp(yy + (m.Kb * u));
        p[3] = 255;
    }

    /// <summary>饱和到 byte 范围。</summary>
    private static byte Clamp(float value) => value switch
    {
        <= 0f => 0,
        >= 255f => 255,
        _ => (byte)(value + 0.5f),
    };

    /// <summary>YUV 到 RGB 的系数集合。</summary>
    private readonly record struct YuvMatrix(
        float YScale, int YOffset, float Kr, float KgU, float KgV, float Kb);
}
