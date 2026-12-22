using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>
/// Motion-compensated interpolation of the temporal midpoint between two frames. The block-grid
/// motion field is upsampled bilinearly per pixel; the previous frame is sampled half a vector
/// forward and the next frame half a vector backward, and the two samples are averaged.
/// </summary>
public static class MotionInterpolator
{
    /// <summary>Writes the midpoint frame between <paramref name="previous"/> and <paramref name="next"/>.</summary>
    /// <param name="previous">Earlier frame.</param>
    /// <param name="next">Later frame.</param>
    /// <param name="destination">Output frame, distinct from the inputs.</param>
    /// <param name="field">Motion field estimated from previous to next.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void InterpolateMidpoint(RgbaImage previous, RgbaImage next, RgbaImage destination, MotionField field)
    {
        int width = previous.Width;
        int height = previous.Height;
        if (next.Width != width || next.Height != height || destination.Width != width || destination.Height != height)
            throw new ArgumentException("Interpolation requires frames of identical size.");

        var columnGrid = new ColumnSample[width];
        float unit = 1f / (field.Scale * field.BlockSize);
        for (int x = 0; x < width; x++)
        {
            float grid = (x + 0.5f) * unit - 0.5f;
            int lower = (int)MathF.Floor(grid);
            float fraction = grid - lower;
            columnGrid[x] = new ColumnSample(
                Math.Clamp(lower, 0, field.Columns - 1),
                Math.Clamp(lower + 1, 0, field.Columns - 1),
                fraction);
        }
        var rowGrid = new ColumnSample[height];
        for (int y = 0; y < height; y++)
        {
            float grid = (y + 0.5f) * unit - 0.5f;
            int lower = (int)MathF.Floor(grid);
            float fraction = grid - lower;
            rowGrid[y] = new ColumnSample(
                Math.Clamp(lower, 0, field.Rows - 1),
                Math.Clamp(lower + 1, 0, field.Rows - 1),
                fraction);
        }

        byte[] previousPixels = previous.Pixels;
        byte[] nextPixels = next.Pixels;
        byte[] output = destination.Pixels;
        float[] flowX = field.FlowX;
        float[] flowY = field.FlowY;
        int columns = field.Columns;
        float scale = field.Scale;

        for (int y = 0; y < height; y++)
        {
            ColumnSample row = rowGrid[y];
            int row0 = row.Lower * columns;
            int row1 = row.Upper * columns;
            float wy = row.Fraction;
            int outputRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                ColumnSample column = columnGrid[x];
                float wx = column.Fraction;
                float topX = flowX[row0 + column.Lower] + (flowX[row0 + column.Upper] - flowX[row0 + column.Lower]) * wx;
                float bottomX = flowX[row1 + column.Lower] + (flowX[row1 + column.Upper] - flowX[row1 + column.Lower]) * wx;
                float vx = (topX + (bottomX - topX) * wy) * scale;
                float topY = flowY[row0 + column.Lower] + (flowY[row0 + column.Upper] - flowY[row0 + column.Lower]) * wx;
                float bottomY = flowY[row1 + column.Lower] + (flowY[row1 + column.Upper] - flowY[row1 + column.Lower]) * wx;
                float vy = (topY + (bottomY - topY) * wy) * scale;

                int o = outputRow + x * 4;
                if (vx == 0f && vy == 0f)
                {
                    output[o] = (byte)((previousPixels[o] + nextPixels[o] + 1) >> 1);
                    output[o + 1] = (byte)((previousPixels[o + 1] + nextPixels[o + 1] + 1) >> 1);
                    output[o + 2] = (byte)((previousPixels[o + 2] + nextPixels[o + 2] + 1) >> 1);
                    output[o + 3] = (byte)((previousPixels[o + 3] + nextPixels[o + 3] + 1) >> 1);
                    continue;
                }
                float halfX = vx * 0.5f;
                float halfY = vy * 0.5f;
                SampleBilinear(previousPixels, width, height, x - halfX, y - halfY, out int pr, out int pg, out int pb, out int pa);
                SampleBilinear(nextPixels, width, height, x + halfX, y + halfY, out int nr, out int ng, out int nb, out int na);
                output[o] = (byte)((pr + nr + 1) >> 1);
                output[o + 1] = (byte)((pg + ng + 1) >> 1);
                output[o + 2] = (byte)((pb + nb + 1) >> 1);
                output[o + 3] = (byte)((pa + na + 1) >> 1);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SampleBilinear(byte[] pixels, int width, int height, float fx, float fy,
        out int r, out int g, out int b, out int a)
    {
        if (fx < 0f) fx = 0f; else if (fx > width - 1) fx = width - 1;
        if (fy < 0f) fy = 0f; else if (fy > height - 1) fy = height - 1;
        int x0 = (int)fx;
        int y0 = (int)fy;
        int x1 = x0 + 1 < width ? x0 + 1 : x0;
        int y1 = y0 + 1 < height ? y0 + 1 : y0;
        float tx = fx - x0;
        float ty = fy - y0;
        int w00 = (int)((1f - tx) * (1f - ty) * 256f + 0.5f);
        int w10 = (int)(tx * (1f - ty) * 256f + 0.5f);
        int w01 = (int)((1f - tx) * ty * 256f + 0.5f);
        int w11 = (int)(tx * ty * 256f + 0.5f);
        int i00 = (y0 * width + x0) * 4;
        int i10 = (y0 * width + x1) * 4;
        int i01 = (y1 * width + x0) * 4;
        int i11 = (y1 * width + x1) * 4;
        r = (pixels[i00] * w00 + pixels[i10] * w10 + pixels[i01] * w01 + pixels[i11] * w11 + 128) >> 8;
        g = (pixels[i00 + 1] * w00 + pixels[i10 + 1] * w10 + pixels[i01 + 1] * w01 + pixels[i11 + 1] * w11 + 128) >> 8;
        b = (pixels[i00 + 2] * w00 + pixels[i10 + 2] * w10 + pixels[i01 + 2] * w01 + pixels[i11 + 2] * w11 + 128) >> 8;
        a = (pixels[i00 + 3] * w00 + pixels[i10 + 3] * w10 + pixels[i01 + 3] * w01 + pixels[i11 + 3] * w11 + 128) >> 8;
    }

    private readonly record struct ColumnSample(int Lower, int Upper, float Fraction);
}
