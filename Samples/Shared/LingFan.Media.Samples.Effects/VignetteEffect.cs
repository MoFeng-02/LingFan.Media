using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>
/// Radial vignette darkening: colour channels are scaled by a smooth falloff that starts at a normalized
/// radius and reaches full strength at the frame corners. Alpha is left untouched.
/// </summary>
public static class VignetteEffect
{
    /// <summary>Applies the vignette in place.</summary>
    /// <param name="image">Image to darken.</param>
    /// <param name="strength">Darkening at the corners in the range 0..1 (0 leaves the image unchanged).</param>
    /// <param name="start">Normalized radius where darkening begins; 0 darkens from the centre outwards.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ApplyInPlace(RgbaImage image, double strength, double start)
    {
        if (strength <= 0 || start >= 1) return;
        if (start < 0) start = 0;

        int width = image.Width;
        int height = image.Height;
        byte[] pixels = image.Pixels;
        double invSpan = 1.0 / (1.0 - start);
        for (int y = 0; y < height; y++)
        {
            double ny = ((y + 0.5) / height) * 2.0 - 1.0;
            double ny2 = ny * ny;
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                double nx = ((x + 0.5) / width) * 2.0 - 1.0;
                double r = Math.Sqrt(nx * nx + ny2);
                double t = (r - start) * invSpan;
                if (t <= 0) continue;
                if (t > 1) t = 1;
                double smooth = t * t * (3.0 - 2.0 * t);
                double factor = 1.0 - strength * smooth;
                int i = row + x * 4;
                pixels[i] = ToByte(pixels[i] * factor);
                pixels[i + 1] = ToByte(pixels[i + 1] * factor);
                pixels[i + 2] = ToByte(pixels[i + 2] * factor);
            }
        }
    }

    private static byte ToByte(double value)
    {
        int rounded = (int)(value + 0.5);
        return rounded <= 0 ? (byte)0 : rounded >= 255 ? (byte)255 : (byte)rounded;
    }
}
