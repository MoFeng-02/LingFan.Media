using System.Runtime.CompilerServices;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects;

/// <summary>
/// Foreground overlays on an RGBA32 canvas: a rounded-corner picture-in-picture thumbnail and a
/// semi-transparent text badge. Both use source-over alpha blending with a coverage mask.
/// </summary>
public static class OverlayEffect
{
    /// <summary>Width in pixels of the foreground thumbnail used for picture-in-picture.</summary>
    public const int DefaultPipWidth = 384;

    /// <summary>Corner radius in pixels of the picture-in-picture mask.</summary>
    public const int PipCornerRadius = 20;

    /// <summary>Distance in pixels between the picture-in-picture inset and the canvas edges.</summary>
    public const int DefaultPipMargin = 40;

    /// <summary>Creates a standalone thumbnail for the picture-in-picture inset.</summary>
    public static RgbaImage CreateThumbnail(RgbaImage source, int width)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        RgbaImage scaled = ImageOps.DownscaleBox(source, width);
        if (!ReferenceEquals(scaled, source)) return scaled;
        var copy = new byte[source.Pixels.Length];
        Array.Copy(source.Pixels, copy, copy.Length);
        return new RgbaImage(source.Width, source.Height, copy);
    }

    /// <summary>
    /// Computes an antialiased rounded-rectangle coverage mask: 255 inside, 0 outside,
    /// with a one-pixel transition along the straight edges and rounded corners.
    /// </summary>
    public static byte[] CreateRoundedRectMask(int width, int height, double radius)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        double clampedRadius = Math.Min(radius, Math.Min(width, height) / 2.0);
        var mask = new byte[width * height];
        double halfW = width / 2.0;
        double halfH = height / 2.0;
        for (int y = 0; y < height; y++)
        {
            double py = y + 0.5 - halfH;
            double qy = Math.Abs(py) - (halfH - clampedRadius);
            for (int x = 0; x < width; x++)
            {
                double px = x + 0.5 - halfW;
                double qx = Math.Abs(px) - (halfW - clampedRadius);
                double outsideX = Math.Max(qx, 0.0);
                double outsideY = Math.Max(qy, 0.0);
                double distance = Math.Sqrt(outsideX * outsideX + outsideY * outsideY)
                    + Math.Min(Math.Max(qx, qy), 0.0) - clampedRadius;
                double coverage = 0.5 - distance;
                if (coverage <= 0) continue;
                mask[y * width + x] = coverage >= 1 ? (byte)255 : (byte)(coverage * 255.0 + 0.5);
            }
        }
        return mask;
    }

    /// <summary>Creates a semi-transparent rounded badge with the given text.</summary>
    /// <param name="text">Badge text rendered with the built-in 5x7 font.</param>
    /// <param name="scale">Font scale multiplier.</param>
    /// <param name="backgroundAlpha">Alpha of the badge plate, 0..255.</param>
    /// <param name="textAlpha">Alpha of the glyph pixels, 0..255.</param>
    public static RgbaImage CreateBadge(string text, int scale, byte backgroundAlpha, byte textAlpha)
    {
        const int paddingX = 12;
        const int paddingY = 8;
        int textWidth = BitmapFont5x7.MeasureWidth(text, scale);
        int textHeight = 7 * scale;
        int width = textWidth + paddingX * 2;
        int height = textHeight + paddingY * 2;
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 18;
            pixels[i + 1] = 22;
            pixels[i + 2] = 30;
            pixels[i + 3] = backgroundAlpha;
        }
        BitmapFont5x7.DrawText(pixels, width, height, paddingX, paddingY, text, scale, 246, 246, 246);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] == 255) pixels[i + 3] = textAlpha;
        }
        return new RgbaImage(width, height, pixels);
    }

    /// <summary>Blends a masked overlay onto the canvas at the given top-left position using source-over.</summary>
    /// <param name="canvas">Destination canvas, modified in place.</param>
    /// <param name="overlay">Overlay pixels with straight (non-premultiplied) alpha.</param>
    /// <param name="mask">Coverage mask of overlay.Width*overlay.Height bytes, 0..255.</param>
    /// <param name="x0">Left position on the canvas; negative values clip.</param>
    /// <param name="y0">Top position on the canvas; negative values clip.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void CompositeMaskedInPlace(RgbaImage canvas, RgbaImage overlay, byte[] mask, int x0, int y0)
    {
        if (mask.Length < overlay.Width * overlay.Height)
            throw new ArgumentException("Mask is smaller than the overlay.", nameof(mask));

        int startX = Math.Max(0, -x0);
        int startY = Math.Max(0, -y0);
        int endX = Math.Min(overlay.Width, canvas.Width - x0);
        int endY = Math.Min(overlay.Height, canvas.Height - y0);
        for (int y = startY; y < endY; y++)
        {
            int overlayRow = y * overlay.Width;
            int canvasRow = (y + y0) * canvas.Width;
            for (int x = startX; x < endX; x++)
            {
                int coverage = mask[overlayRow + x];
                if (coverage == 0) continue;
                int s = (overlayRow + x) * 4;
                int sourceAlpha = overlay.Pixels[s + 3];
                if (sourceAlpha == 0) continue;
                int alpha = (coverage * sourceAlpha + 127) / 255;
                int d = (canvasRow + x + x0) * 4;
                BlendChannel(canvas.Pixels, d, overlay.Pixels[s], alpha);
                BlendChannel(canvas.Pixels, d + 1, overlay.Pixels[s + 1], alpha);
                BlendChannel(canvas.Pixels, d + 2, overlay.Pixels[s + 2], alpha);
                BlendChannel(canvas.Pixels, d + 3, overlay.Pixels[s + 3], alpha);
            }
        }
    }

    /// <summary>Computes the blended channel value for a straight-alpha source-over operation.</summary>
    public static byte BlendChannelValue(byte destination, byte source, int alpha)
    {
        return (byte)((source * alpha + destination * (255 - alpha) + 127) / 255);
    }

    private static void BlendChannel(byte[] pixels, int offset, byte source, int alpha)
    {
        pixels[offset] = (byte)((source * alpha + pixels[offset] * (255 - alpha) + 127) / 255);
    }
}
