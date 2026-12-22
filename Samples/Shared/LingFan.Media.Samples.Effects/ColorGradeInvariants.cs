using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>Result of one in-memory invariant check of an effect.</summary>
public sealed record EffectInvariantResult(string Id, bool Passed, string Detail);

/// <summary>Property-based checks of the colour grading effect on synthetic patterns.</summary>
public static class ColorGradeInvariants
{
    /// <summary>Runs identity, greyscale, clamping and monotonicity checks.</summary>
    public static IReadOnlyList<EffectInvariantResult> Run()
    {
        RgbaImage pattern = CreatePattern();
        var results = new List<EffectInvariantResult>();

        RgbaImage identity = ColorGradeEffect.Apply(pattern, new ColorGradeParameters());
        results.Add(new EffectInvariantResult(
            "color-grade-identity",
            SamePixels(pattern, identity),
            "identity parameters leave every pixel unchanged"));

        RgbaImage grey = ColorGradeEffect.Apply(pattern, new ColorGradeParameters { Saturation = 0.0 });
        results.Add(new EffectInvariantResult(
            "color-grade-greyscale",
            IsGreyscale(grey),
            "saturation=0 makes R=G=B for every pixel"));

        RgbaImage bright = ColorGradeEffect.Apply(pattern, new ColorGradeParameters { Brightness = 10.0 });
        RgbaImage dark = ColorGradeEffect.Apply(pattern, new ColorGradeParameters { Brightness = -10.0 });
        results.Add(new EffectInvariantResult(
            "color-grade-clamping",
            AllChannelsEqual(bright, 255) && AllChannelsEqual(dark, 0),
            "extreme brightness clamps every colour channel to 0 or 255"));

        RgbaImage lifted = ColorGradeEffect.Apply(pattern, new ColorGradeParameters { Brightness = 0.2 });
        results.Add(new EffectInvariantResult(
            "color-grade-monotonic-brightness",
            ChannelsNotLower(lifted, pattern),
            "positive brightness never lowers any colour channel"));

        return results;
    }

    private static RgbaImage CreatePattern()
    {
        const int width = 32;
        const int height = 8;
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                pixels[i] = (byte)(x * 8);
                pixels[i + 1] = (byte)(y * 32);
                pixels[i + 2] = (byte)((x * 5 + y * 11) % 256);
                pixels[i + 3] = 255;
            }
        }
        return new RgbaImage(width, height, pixels);
    }

    private static bool SamePixels(RgbaImage a, RgbaImage b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;
        int length = a.Width * a.Height * 4;
        for (int i = 0; i < length; i++)
            if (a.Pixels[i] != b.Pixels[i]) return false;
        return true;
    }

    private static bool IsGreyscale(RgbaImage image)
    {
        int length = image.Width * image.Height * 4;
        for (int i = 0; i < length; i += 4)
            if (image.Pixels[i] != image.Pixels[i + 1] || image.Pixels[i] != image.Pixels[i + 2]) return false;
        return true;
    }

    private static bool AllChannelsEqual(RgbaImage image, byte value)
    {
        int length = image.Width * image.Height * 4;
        for (int i = 0; i < length; i += 4)
        {
            if (image.Pixels[i] != value || image.Pixels[i + 1] != value || image.Pixels[i + 2] != value) return false;
        }
        return true;
    }

    private static bool ChannelsNotLower(RgbaImage lifted, RgbaImage original)
    {
        int length = lifted.Width * lifted.Height * 4;
        for (int i = 0; i < length; i += 4)
        {
            for (int c = 0; c < 3; c++)
                if (lifted.Pixels[i + c] < original.Pixels[i + c]) return false;
        }
        return true;
    }
}
