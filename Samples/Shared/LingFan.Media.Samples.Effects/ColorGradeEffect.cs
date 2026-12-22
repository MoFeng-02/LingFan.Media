using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>Parameters of the simple colour grading effect.</summary>
public sealed record ColorGradeParameters
{
    /// <summary>Brightness offset applied after contrast, in normalized units (0.1 means +10% of full scale).</summary>
    public double Brightness { get; init; }

    /// <summary>Contrast multiplier around mid-grey (1.0 keeps contrast unchanged).</summary>
    public double Contrast { get; init; } = 1.0;

    /// <summary>Saturation multiplier around Rec.709 luma (1.0 keeps saturation, 0.0 produces greyscale).</summary>
    public double Saturation { get; init; } = 1.0;
}

/// <summary>
/// Simple single-pass, per-pixel colour grading: contrast around mid-grey, then brightness, then saturation.
/// Pure CPU arithmetic on RGBA32 pixels; deterministic for identical input and parameters.
/// </summary>
public static class ColorGradeEffect
{
    /// <summary>Applies the effect in place to an RGBA32 image; alpha is preserved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void ApplyInPlace(RgbaImage image, ColorGradeParameters parameters)
    {
        byte[] pixels = image.Pixels;
        int pixelCount = image.Width * image.Height;

        // Contrast and brightness are per-channel affine transforms: precompute them once per call.
        Span<float> tone = stackalloc float[256];
        for (int v = 0; v < 256; v++)
        {
            double x = v / 255.0;
            tone[v] = (float)((x - 0.5) * parameters.Contrast + 0.5 + parameters.Brightness);
        }

        float saturation = (float)parameters.Saturation;
        float neutral = 1f - saturation;
        for (int p = 0; p < pixelCount; p++)
        {
            int i = p * 4;
            float r = tone[pixels[i]];
            float g = tone[pixels[i + 1]];
            float b = tone[pixels[i + 2]];

            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            pixels[i] = ToByte(saturation * r + neutral * luma);
            pixels[i + 1] = ToByte(saturation * g + neutral * luma);
            pixels[i + 2] = ToByte(saturation * b + neutral * luma);
        }
    }

    /// <summary>Returns a graded copy; the source image is left unchanged.</summary>
    public static RgbaImage Apply(RgbaImage source, ColorGradeParameters parameters)
    {
        var pixels = new byte[source.Width * source.Height * 4];
        Array.Copy(source.Pixels, pixels, pixels.Length);
        var copy = new RgbaImage(source.Width, source.Height, pixels);
        ApplyInPlace(copy, parameters);
        return copy;
    }

    private static byte ToByte(float value)
    {
        if (value <= 0f) return 0;
        if (value >= 1f) return 255;
        return (byte)(value * 255f + 0.5f);
    }
}
