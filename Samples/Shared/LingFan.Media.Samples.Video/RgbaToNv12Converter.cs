using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Video;

/// <summary>Converts RGBA32 frames to NV12 (BT.601 limited range) for encoders that consume YUV.</summary>
public static class RgbaToNv12Converter
{
    /// <summary>Converts into the supplied NV12 buffer, which must hold width * height * 3 / 2 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Convert(RgbaImage image, Span<byte> nv12)
    {
        int width = image.Width;
        int height = image.Height;
        if ((width & 1) != 0 || (height & 1) != 0)
            throw new ArgumentException("NV12 requires even width and height.", nameof(image));
        int required = width * height * 3 / 2;
        if (nv12.Length < required)
            throw new ArgumentException("NV12 buffer is too small.", nameof(nv12));

        ReadOnlySpan<byte> pixels = image.Pixels;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                int i = (row + x) * 4;
                int r = pixels[i];
                int g = pixels[i + 1];
                int b = pixels[i + 2];
                nv12[row + x] = (byte)Clamp(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
            }
        }

        int ySize = width * height;
        for (int y = 0; y < height; y += 2)
        {
            for (int x = 0; x < width; x += 2)
            {
                int r = 0, g = 0, b = 0;
                for (int dy = 0; dy < 2; dy++)
                {
                    int rowBase = ((y + dy) * width + x) * 4;
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int i = rowBase + dx * 4;
                        r += pixels[i];
                        g += pixels[i + 1];
                        b += pixels[i + 2];
                    }
                }
                r >>= 2;
                g >>= 2;
                b >>= 2;
                int u = ((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128;
                int v = ((112 * r - 94 * g - 18 * b + 128) >> 8) + 128;
                int uvIndex = ySize + (y / 2) * width + x;
                nv12[uvIndex] = (byte)Clamp(u);
                nv12[uvIndex + 1] = (byte)Clamp(v);
            }
        }
    }

    private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;
}
