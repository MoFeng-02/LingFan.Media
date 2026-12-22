using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>
/// Separable box blur on RGBA32 images. Each pass averages a sliding window of 2*radius+1 samples
/// with clamped edge coordinates and integer rounding; the result is deterministic for identical input.
/// </summary>
public static class BoxBlurEffect
{
    /// <summary>Applies a horizontal then vertical box blur in place.</summary>
    /// <param name="image">Image to blur in place.</param>
    /// <param name="radius">Window radius in pixels; values below one leave the image unchanged.</param>
    /// <param name="scratch">Caller-owned intermediate buffer of at least width*height*4 bytes.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ApplyInPlace(RgbaImage image, int radius, byte[] scratch)
    {
        if (radius <= 0) return;
        int width = image.Width;
        int height = image.Height;
        int required = width * height * 4;
        if (scratch.Length < required)
            throw new ArgumentException("Scratch buffer is smaller than the image.", nameof(scratch));

        BlurHorizontal(image.Pixels, scratch, width, height, radius);
        BlurVertical(scratch, image.Pixels, width, height, radius);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void BlurHorizontal(byte[] source, byte[] target, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        int half = window / 2;
        for (int y = 0; y < height; y++)
        {
            int row = y * width * 4;
            int sumR = 0, sumG = 0, sumB = 0, sumA = 0;
            for (int k = -radius; k <= radius; k++)
            {
                int sx = Math.Clamp(k, 0, width - 1);
                int s = row + sx * 4;
                sumR += source[s];
                sumG += source[s + 1];
                sumB += source[s + 2];
                sumA += source[s + 3];
            }
            for (int x = 0; x < width; x++)
            {
                int d = row + x * 4;
                target[d] = (byte)((sumR + half) / window);
                target[d + 1] = (byte)((sumG + half) / window);
                target[d + 2] = (byte)((sumB + half) / window);
                target[d + 3] = (byte)((sumA + half) / window);

                int addX = Math.Min(x + radius + 1, width - 1);
                int removeX = Math.Max(x - radius, 0);
                int a = row + addX * 4;
                int r = row + removeX * 4;
                sumR += source[a] - source[r];
                sumG += source[a + 1] - source[r + 1];
                sumB += source[a + 2] - source[r + 2];
                sumA += source[a + 3] - source[r + 3];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void BlurVertical(byte[] source, byte[] target, int width, int height, int radius)
    {
        int window = radius * 2 + 1;
        int half = window / 2;
        int stride = width * 4;
        for (int x = 0; x < width; x++)
        {
            int column = x * 4;
            int sumR = 0, sumG = 0, sumB = 0, sumA = 0;
            for (int k = -radius; k <= radius; k++)
            {
                int sy = Math.Clamp(k, 0, height - 1);
                int s = sy * stride + column;
                sumR += source[s];
                sumG += source[s + 1];
                sumB += source[s + 2];
                sumA += source[s + 3];
            }
            for (int y = 0; y < height; y++)
            {
                int d = y * stride + column;
                target[d] = (byte)((sumR + half) / window);
                target[d + 1] = (byte)((sumG + half) / window);
                target[d + 2] = (byte)((sumB + half) / window);
                target[d + 3] = (byte)((sumA + half) / window);

                int addY = Math.Min(y + radius + 1, height - 1);
                int removeY = Math.Max(y - radius, 0);
                int a = addY * stride + column;
                int r = removeY * stride + column;
                sumR += source[a] - source[r];
                sumG += source[a + 1] - source[r + 1];
                sumB += source[a + 2] - source[r + 2];
                sumA += source[a + 3] - source[r + 3];
            }
        }
    }
}
