namespace LingFan.Media.Samples.Bundle;

/// <summary>Dense RGBA32 image (row-major, stride = width * 4).</summary>
public sealed class RgbaImage
{
    /// <summary>Creates an image over an RGBA32 pixel buffer.</summary>
    public RgbaImage(int width, int height, byte[] pixels)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        if (pixels.Length < width * height * 4) throw new ArgumentException("Pixel buffer is smaller than width * height * 4.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    /// <summary>RGBA32 pixels.</summary>
    public byte[] Pixels { get; }
}

/// <summary>Small pure-managed image operations used by the run bundle.</summary>
public static class ImageOps
{
    /// <summary>Downscales by box averaging so the width does not exceed maxWidth; returns the input when already small enough.</summary>
    public static RgbaImage DownscaleBox(RgbaImage source, int maxWidth)
    {
        if (maxWidth <= 0) throw new ArgumentOutOfRangeException(nameof(maxWidth));
        if (source.Width <= maxWidth) return source;

        int dstW = maxWidth;
        int dstH = Math.Max(1, (int)Math.Round(source.Height * (double)dstW / source.Width));
        var dst = new byte[dstW * dstH * 4];
        for (int y = 0; y < dstH; y++)
        {
            int sy0 = y * source.Height / dstH;
            int sy1 = Math.Max(sy0 + 1, (y + 1) * source.Height / dstH);
            for (int x = 0; x < dstW; x++)
            {
                int sx0 = x * source.Width / dstW;
                int sx1 = Math.Max(sx0 + 1, (x + 1) * source.Width / dstW);
                int r = 0, g = 0, b = 0, a = 0, n = 0;
                for (int sy = sy0; sy < sy1; sy++)
                {
                    int rowBase = sy * source.Width * 4;
                    for (int sx = sx0; sx < sx1; sx++)
                    {
                        int i = rowBase + sx * 4;
                        r += source.Pixels[i];
                        g += source.Pixels[i + 1];
                        b += source.Pixels[i + 2];
                        a += source.Pixels[i + 3];
                        n++;
                    }
                }
                int o = (y * dstW + x) * 4;
                dst[o] = (byte)(r / n);
                dst[o + 1] = (byte)(g / n);
                dst[o + 2] = (byte)(b / n);
                dst[o + 3] = (byte)(a / n);
            }
        }
        return new RgbaImage(dstW, dstH, dst);
    }
}
