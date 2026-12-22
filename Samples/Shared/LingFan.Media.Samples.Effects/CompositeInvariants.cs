using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>Reference checks of the composite building blocks on small synthetic images.</summary>
public static class CompositeInvariants
{
    /// <summary>Runs the blur, vignette, mask and alpha-blend reference checks.</summary>
    public static IReadOnlyList<EffectInvariantResult> Run()
    {
        var results = new List<EffectInvariantResult>();
        RgbaImage pattern = CreatePattern(29, 19);

        results.Add(CheckBlur(pattern));
        results.Add(CheckVignette(pattern));
        results.Add(CheckRoundedMask());
        results.Add(CheckAlphaBlend());
        results.Add(CheckBadge());
        return results;
    }

    private static EffectInvariantResult CheckBlur(RgbaImage pattern)
    {
        const int radius = 2;
        var actualPixels = new byte[pattern.Pixels.Length];
        Array.Copy(pattern.Pixels, actualPixels, actualPixels.Length);
        var actual = new RgbaImage(pattern.Width, pattern.Height, actualPixels);
        BoxBlurEffect.ApplyInPlace(actual, radius, new byte[actualPixels.Length]);

        int width = pattern.Width;
        int height = pattern.Height;
        byte[] horizontal = NaivePass(pattern.Pixels, width, height, radius, horizontal: true);
        byte[] expected = NaivePass(horizontal, width, height, radius, horizontal: false);
        int maxDiff = MaxDifference(actual.Pixels, expected);
        return new EffectInvariantResult(
            "blur-matches-reference",
            maxDiff == 0,
            $"separable sliding-window box blur vs naive two-pass reference: max channel difference={maxDiff}");
    }

    private static EffectInvariantResult CheckVignette(RgbaImage pattern)
    {
        const double strength = 0.4;
        const double start = 0.45;
        var actualPixels = new byte[pattern.Pixels.Length];
        Array.Copy(pattern.Pixels, actualPixels, actualPixels.Length);
        var actual = new RgbaImage(pattern.Width, pattern.Height, actualPixels);
        VignetteEffect.ApplyInPlace(actual, strength, start);

        int maxDiff = 0;
        for (int y = 0; y < pattern.Height; y++)
        {
            double ny = ((y + 0.5) / pattern.Height) * 2.0 - 1.0;
            for (int x = 0; x < pattern.Width; x++)
            {
                double nx = ((x + 0.5) / pattern.Width) * 2.0 - 1.0;
                double r = Math.Sqrt(nx * nx + ny * ny);
                double t = Math.Clamp((r - start) / (1.0 - start), 0.0, 1.0);
                double factor = 1.0 - strength * t * t * (3.0 - 2.0 * t);
                int i = (y * pattern.Width + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    int expected = (int)(pattern.Pixels[i + c] * factor + 0.5);
                    expected = Math.Clamp(expected, 0, 255);
                    maxDiff = Math.Max(maxDiff, Math.Abs(actual.Pixels[i + c] - expected));
                }
                maxDiff = Math.Max(maxDiff, Math.Abs(actual.Pixels[i + 3] - pattern.Pixels[i + 3]));
            }
        }
        return new EffectInvariantResult(
            "vignette-matches-reference",
            maxDiff == 0,
            $"analytic radial falloff reference: max channel difference={maxDiff}");
    }

    private static EffectInvariantResult CheckRoundedMask()
    {
        const int width = 120;
        const int height = 80;
        const int radius = 20;
        byte[] mask = OverlayEffect.CreateRoundedRectMask(width, height, radius);
        bool cornersClear = mask[0] == 0 && mask[width - 1] == 0 && mask[(height - 1) * width] == 0 && mask[height * width - 1] == 0;
        bool centerFull = mask[(height / 2) * width + width / 2] == 255;
        bool symmetric = true;
        for (int y = 0; y < height && symmetric; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte value = mask[y * width + x];
                if (value != mask[y * width + (width - 1 - x)] || value != mask[(height - 1 - y) * width + x])
                {
                    symmetric = false;
                    break;
                }
            }
        }
        bool passed = cornersClear && centerFull && symmetric;
        return new EffectInvariantResult(
            "rounded-mask-shape",
            passed,
            $"cornersClear={cornersClear} centerFull={centerFull} symmetric={symmetric}");
    }

    private static EffectInvariantResult CheckAlphaBlend()
    {
        RgbaImage canvas = CreatePattern(16, 12);
        RgbaImage overlay = CreatePattern(7, 6);
        var mask = new byte[overlay.Width * overlay.Height];
        for (int i = 0; i < mask.Length; i++) mask[i] = (byte)((i * 37 + 11) % 256);

        int x0 = 11;
        int y0 = 9;
        var expected = new byte[canvas.Pixels.Length];
        Array.Copy(canvas.Pixels, expected, expected.Length);
        for (int y = 0; y < overlay.Height; y++)
        {
            for (int x = 0; x < overlay.Width; x++)
            {
                int px = x + x0;
                int py = y + y0;
                if (px < 0 || px >= canvas.Width || py < 0 || py >= canvas.Height) continue;
                int s = (y * overlay.Width + x) * 4;
                int d = (py * canvas.Width + px) * 4;
                int alpha = (mask[y * overlay.Width + x] * overlay.Pixels[s + 3] + 127) / 255;
                for (int c = 0; c < 4; c++)
                {
                    expected[d + c] = (byte)((overlay.Pixels[s + c] * alpha + expected[d + c] * (255 - alpha) + 127) / 255);
                }
            }
        }
        OverlayEffect.CompositeMaskedInPlace(canvas, overlay, mask, x0, y0);
        int maxDiff = MaxDifference(canvas.Pixels, expected);
        return new EffectInvariantResult(
            "alpha-blend-matches-reference",
            maxDiff == 0,
            $"source-over with coverage mask and clipping vs reference: max channel difference={maxDiff}");
    }

    private static EffectInvariantResult CheckBadge()
    {
        const byte backgroundAlpha = 150;
        const byte textAlpha = 235;
        RgbaImage badge = OverlayEffect.CreateBadge("LINGFAN", 2, backgroundAlpha, textAlpha);
        byte[] mask = OverlayEffect.CreateRoundedRectMask(badge.Width, badge.Height, 8);
        bool hasPlate = false;
        bool hasText = false;
        for (int i = 0; i < badge.Width * badge.Height; i++)
        {
            if (mask[i] == 0) continue;
            byte alpha = badge.Pixels[i * 4 + 3];
            if (alpha == backgroundAlpha) hasPlate = true;
            if (alpha == textAlpha) hasText = true;
        }
        bool cornersClear = mask[0] == 0 && mask[mask.Length - 1] == 0;
        return new EffectInvariantResult(
            "watermark-badge-layers",
            hasPlate && hasText && cornersClear,
            $"plate={hasPlate} text={hasText} roundedCorners={cornersClear}");
    }

    private static byte[] NaivePass(byte[] source, int width, int height, int radius, bool horizontal)
    {
        var target = new byte[source.Length];
        int window = radius * 2 + 1;
        int half = window / 2;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int sumR = 0, sumG = 0, sumB = 0, sumA = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = horizontal ? Math.Clamp(x + k, 0, width - 1) : x;
                    int sy = horizontal ? y : Math.Clamp(y + k, 0, height - 1);
                    int s = (sy * width + sx) * 4;
                    sumR += source[s];
                    sumG += source[s + 1];
                    sumB += source[s + 2];
                    sumA += source[s + 3];
                }
                int d = (y * width + x) * 4;
                target[d] = (byte)((sumR + half) / window);
                target[d + 1] = (byte)((sumG + half) / window);
                target[d + 2] = (byte)((sumB + half) / window);
                target[d + 3] = (byte)((sumA + half) / window);
            }
        }
        return target;
    }

    private static RgbaImage CreatePattern(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        uint state = 0x9E3779B9u;
        for (int i = 0; i < pixels.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            pixels[i] = (byte)(state >> 24);
        }
        return new RgbaImage(width, height, pixels);
    }

    private static int MaxDifference(byte[] a, byte[] b)
    {
        int max = 0;
        int length = Math.Min(a.Length, b.Length);
        for (int i = 0; i < length; i++)
        {
            int diff = Math.Abs(a[i] - b[i]);
            if (diff > max) max = diff;
        }
        return max;
    }
}
