using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>Block-grid motion field in flow-resolution pixels; one vector per block.</summary>
public sealed class MotionField
{
    /// <summary>Number of block columns.</summary>
    public required int Columns { get; init; }

    /// <summary>Number of block rows.</summary>
    public required int Rows { get; init; }

    /// <summary>Block edge in flow-resolution pixels.</summary>
    public required int BlockSize { get; init; }

    /// <summary>Full-resolution pixels per flow-resolution pixel.</summary>
    public required int Scale { get; init; }

    /// <summary>Horizontal displacement per block, in flow-resolution pixels (positive points right).</summary>
    public required float[] FlowX { get; init; }

    /// <summary>Vertical displacement per block, in flow-resolution pixels (positive points down).</summary>
    public required float[] FlowY { get; init; }
}

/// <summary>
/// Block-matching motion estimation between two consecutive frames. Luma is averaged to a reduced
/// resolution, each block picks the displacement with the lowest sum of absolute differences
/// (ties broken by the smallest squared displacement), and vectors are stored per block.
/// </summary>
public static class BlockMotionEstimator
{
    /// <summary>Default reduction factor from full resolution to the motion field grid.</summary>
    public const int DefaultScale = 8;

    /// <summary>Default block edge in flow-resolution pixels.</summary>
    public const int DefaultBlockSize = 8;

    /// <summary>Default search radius in flow-resolution pixels.</summary>
    public const int DefaultSearchRadius = 6;

    /// <summary>Estimates the motion field from <paramref name="previous"/> to <paramref name="next"/>.</summary>
    /// <param name="previous">Frame at the earlier timestamp.</param>
    /// <param name="next">Frame at the later timestamp.</param>
    /// <param name="scale">Reduction factor for the motion grid; must be at least one.</param>
    /// <param name="blockSize">Block edge in flow-resolution pixels; must be at least one.</param>
    /// <param name="searchRadius">Maximum displacement in flow-resolution pixels; must be non-negative.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static MotionField Estimate(RgbaImage previous, RgbaImage next,
        int scale = DefaultScale, int blockSize = DefaultBlockSize, int searchRadius = DefaultSearchRadius)
    {
        if (previous.Width != next.Width || previous.Height != next.Height)
            throw new ArgumentException("Motion estimation requires frames of identical size.");
        if (scale < 1) throw new ArgumentOutOfRangeException(nameof(scale));
        if (blockSize < 1) throw new ArgumentOutOfRangeException(nameof(blockSize));
        if (searchRadius < 0) throw new ArgumentOutOfRangeException(nameof(searchRadius));

        int width = previous.Width;
        int height = previous.Height;
        int lowWidth = (width + scale - 1) / scale;
        int lowHeight = (height + scale - 1) / scale;
        byte[] previousLuma = DownscaleLuma(previous, scale, lowWidth, lowHeight);
        byte[] nextLuma = DownscaleLuma(next, scale, lowWidth, lowHeight);

        int columns = (lowWidth + blockSize - 1) / blockSize;
        int rows = (lowHeight + blockSize - 1) / blockSize;
        var flowX = new float[columns * rows];
        var flowY = new float[columns * rows];

        for (int by = 0; by < rows; by++)
        {
            for (int bx = 0; bx < columns; bx++)
            {
                int x0 = bx * blockSize;
                int y0 = by * blockSize;
                int x1 = Math.Min(x0 + blockSize, lowWidth);
                int y1 = Math.Min(y0 + blockSize, lowHeight);
                long bestScore = long.MaxValue;
                int bestDx = 0;
                int bestDy = 0;
                for (int dy = -searchRadius; dy <= searchRadius; dy++)
                {
                    for (int dx = -searchRadius; dx <= searchRadius; dx++)
                    {
                        int sad = 0;
                        for (int y = y0; y < y1; y++)
                        {
                            int nextRow = Math.Clamp(y + dy, 0, lowHeight - 1) * lowWidth;
                            int previousRow = y * lowWidth;
                            for (int x = x0; x < x1; x++)
                            {
                                int nextColumn = Math.Clamp(x + dx, 0, lowWidth - 1);
                                sad += Math.Abs(previousLuma[previousRow + x] - nextLuma[nextRow + nextColumn]);
                            }
                        }
                        long score = (long)sad * 4096 + dx * dx + dy * dy;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestDx = dx;
                            bestDy = dy;
                        }
                    }
                }
                int index = by * columns + bx;
                flowX[index] = bestDx;
                flowY[index] = bestDy;
            }
        }

        return new MotionField
        {
            Columns = columns,
            Rows = rows,
            BlockSize = blockSize,
            Scale = scale,
            FlowX = flowX,
            FlowY = flowY,
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static byte[] DownscaleLuma(RgbaImage image, int scale, int lowWidth, int lowHeight)
    {
        var luma = new byte[lowWidth * lowHeight];
        byte[] pixels = image.Pixels;
        int width = image.Width;
        int height = image.Height;
        for (int ly = 0; ly < lowHeight; ly++)
        {
            int y0 = ly * scale;
            int y1 = Math.Min(y0 + scale, height);
            for (int lx = 0; lx < lowWidth; lx++)
            {
                int x0 = lx * scale;
                int x1 = Math.Min(x0 + scale, width);
                int sum = 0;
                int count = 0;
                for (int y = y0; y < y1; y++)
                {
                    int row = y * width;
                    for (int x = x0; x < x1; x++)
                    {
                        int i = (row + x) * 4;
                        sum += (54 * pixels[i] + 183 * pixels[i + 1] + 19 * pixels[i + 2]) >> 8;
                        count++;
                    }
                }
                luma[ly * lowWidth + lx] = (byte)(sum / count);
            }
        }
        return luma;
    }
}
