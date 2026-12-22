using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>Reference checks of motion estimation and midpoint interpolation on synthetic frames.</summary>
public static class InterpolationInvariants
{
    /// <summary>Runs static-frame identity and translating-object midpoint checks.</summary>
    public static IReadOnlyList<EffectInvariantResult> Run()
    {
        return new List<EffectInvariantResult>
        {
            CheckStaticIdentity(),
            CheckTranslation(),
        };
    }

    private static EffectInvariantResult CheckStaticIdentity()
    {
        RgbaImage previous = CreateNoise(96, 64);
        var nextPixels = new byte[previous.Pixels.Length];
        Array.Copy(previous.Pixels, nextPixels, nextPixels.Length);
        var next = new RgbaImage(previous.Width, previous.Height, nextPixels);
        MotionField field = BlockMotionEstimator.Estimate(previous, next, scale: 4, blockSize: 8, searchRadius: 4);
        var output = new RgbaImage(previous.Width, previous.Height, new byte[previous.Pixels.Length]);
        MotionInterpolator.InterpolateMidpoint(previous, next, output, field);
        int maxDiff = 0;
        for (int i = 0; i < output.Pixels.Length; i++)
            maxDiff = Math.Max(maxDiff, Math.Abs(output.Pixels[i] - previous.Pixels[i]));
        return new EffectInvariantResult(
            "interpolation-static-identity",
            maxDiff == 0,
            $"identical consecutive frames reproduce the input: max channel difference={maxDiff}");
    }

    private static EffectInvariantResult CheckTranslation()
    {
        const int width = 128;
        const int height = 96;
        const int shift = 8;
        const int objectX = 32;
        const int objectWidth = 64;
        const int objectY = 32;
        const int objectHeight = 32;
        RgbaImage previous = CreateFlat(width, height, 16);
        RgbaImage next = CreateFlat(width, height, 16);
        FillRect(previous, objectX, objectY, objectWidth, objectHeight, 230);
        FillRect(next, objectX + shift, objectY, objectWidth, objectHeight, 230);

        MotionField field = BlockMotionEstimator.Estimate(previous, next, scale: 4, blockSize: 8, searchRadius: 4);
        int blockIndex = 1 * field.Columns + 1;
        float flowX = field.FlowX[blockIndex];
        float flowY = field.FlowY[blockIndex];
        bool tracked = Math.Abs(flowX - 2f) < 0.001f && Math.Abs(flowY) < 0.001f;

        var output = new RgbaImage(width, height, new byte[width * height * 4]);
        MotionInterpolator.InterpolateMidpoint(previous, next, output, field);
        int leftEdge = LumaAt(output, 38, 48);
        int leftOutside = LumaAt(output, 30, 48);
        int center = LumaAt(output, 52, 48);
        int rightEdge = LumaAt(output, 97, 48);
        int rightOutside = LumaAt(output, 108, 48);
        int naiveLeft = (LumaAt(previous, 38, 48) + LumaAt(next, 38, 48) + 1) / 2;
        int naiveRight = (LumaAt(previous, 97, 48) + LumaAt(next, 97, 48) + 1) / 2;
        bool edgesMoved = leftEdge > 180 && rightEdge > 180 && center > 180;
        bool outsideDark = leftOutside < 60 && rightOutside < 60;
        bool sharperThanAverage = leftEdge - naiveLeft > 40 && rightEdge - naiveRight > 40;
        bool passed = tracked && edgesMoved && outsideDark && sharperThanAverage;
        return new EffectInvariantResult(
            "interpolation-motion-compensated",
            passed,
            $"block flow=({flowX},{flowY}) tracked={tracked} edges={leftEdge}/{rightEdge} center={center} outside={leftOutside}/{rightOutside} naive={naiveLeft}/{naiveRight}");
    }

    private static RgbaImage CreateFlat(int width, int height, byte value)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = value;
            pixels[i + 1] = value;
            pixels[i + 2] = value;
            pixels[i + 3] = 255;
        }
        return new RgbaImage(width, height, pixels);
    }

    private static void FillRect(RgbaImage image, int x0, int y0, int width, int height, byte value)
    {
        for (int y = y0; y < y0 + height; y++)
        {
            for (int x = x0; x < x0 + width; x++)
            {
                int i = (y * image.Width + x) * 4;
                image.Pixels[i] = value;
                image.Pixels[i + 1] = value;
                image.Pixels[i + 2] = value;
                image.Pixels[i + 3] = 255;
            }
        }
    }

    private static RgbaImage CreateNoise(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        uint state = 0x1234567u;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            pixels[i] = (byte)(state >> 24);
            pixels[i + 1] = (byte)(state >> 16);
            pixels[i + 2] = (byte)(state >> 8);
            pixels[i + 3] = 255;
        }
        return new RgbaImage(width, height, pixels);
    }

    private static int LumaAt(RgbaImage image, int x, int y)
    {
        int i = (y * image.Width + x) * 4;
        return (54 * image.Pixels[i] + 183 * image.Pixels[i + 1] + 19 * image.Pixels[i + 2]) >> 8;
    }
}
