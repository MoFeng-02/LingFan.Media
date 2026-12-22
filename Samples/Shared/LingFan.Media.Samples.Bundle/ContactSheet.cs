namespace LingFan.Media.Samples.Bundle;

/// <summary>One labeled thumbnail in a contact sheet.</summary>
public sealed class ContactTile
{
    /// <summary>Creates a tile from a downscaled image and its label.</summary>
    public ContactTile(RgbaImage thumbnail, string label)
    {
        Thumbnail = thumbnail;
        Label = label;
    }

    /// <summary>Tile image.</summary>
    public RgbaImage Thumbnail { get; }

    /// <summary>Text drawn under the tile.</summary>
    public string Label { get; }
}

/// <summary>Builds a labeled grid of sampled frames as one PNG.</summary>
public static class ContactSheet
{
    private const int MaxColumns = 4;
    private const int LabelBandHeight = 30;
    private const int LabelPadding = 8;

    /// <summary>Writes the contact sheet PNG; does nothing when there are no tiles.</summary>
    public static void Build(IReadOnlyList<ContactTile> tiles, string path)
    {
        if (tiles.Count == 0) return;

        int columns = Math.Min(MaxColumns, tiles.Count);
        int rows = (tiles.Count + columns - 1) / columns;
        int tileWidth = tiles.Max(t => t.Thumbnail.Width);
        int tileHeight = tiles.Max(t => t.Thumbnail.Height);
        int cellWidth = tileWidth;
        int cellHeight = tileHeight + LabelBandHeight;
        int sheetWidth = columns * cellWidth;
        int sheetHeight = rows * cellHeight;

        var pixels = new byte[sheetWidth * sheetHeight * 4];
        FillRect(pixels, sheetWidth, sheetHeight, 0, 0, sheetWidth, sheetHeight, 24, 26, 32);

        for (int i = 0; i < tiles.Count; i++)
        {
            ContactTile tile = tiles[i];
            int cellX = (i % columns) * cellWidth;
            int cellY = (i / columns) * cellHeight;
            Blit(tile.Thumbnail, pixels, sheetWidth, sheetHeight, cellX, cellY);
            FillRect(pixels, sheetWidth, sheetHeight, cellX, cellY + tileHeight, cellWidth, LabelBandHeight, 40, 44, 52);

            int scale = 2;
            if (BitmapFont5x7.MeasureWidth(tile.Label, scale) + LabelPadding * 2 > cellWidth) scale = 1;
            BitmapFont5x7.DrawText(pixels, sheetWidth, sheetHeight, cellX + LabelPadding, cellY + tileHeight + 7, tile.Label, scale, 240, 240, 240);
        }

        PngWriter.EncodeRgba(path, sheetWidth, sheetHeight, pixels);
    }

    private static void Blit(RgbaImage image, byte[] canvas, int canvasWidth, int canvasHeight, int x, int y)
    {
        for (int row = 0; row < image.Height; row++)
        {
            int py = y + row;
            if (py < 0 || py >= canvasHeight) continue;
            for (int col = 0; col < image.Width; col++)
            {
                int px = x + col;
                if (px < 0 || px >= canvasWidth) continue;
                int source = (row * image.Width + col) * 4;
                int target = (py * canvasWidth + px) * 4;
                canvas[target] = image.Pixels[source];
                canvas[target + 1] = image.Pixels[source + 1];
                canvas[target + 2] = image.Pixels[source + 2];
                canvas[target + 3] = image.Pixels[source + 3];
            }
        }
    }

    private static void FillRect(byte[] canvas, int canvasWidth, int canvasHeight, int x, int y, int width, int height, byte r, byte g, byte b)
    {
        for (int row = y; row < y + height && row < canvasHeight; row++)
        {
            if (row < 0) continue;
            for (int col = x; col < x + width && col < canvasWidth; col++)
            {
                if (col < 0) continue;
                int offset = (row * canvasWidth + col) * 4;
                canvas[offset] = r;
                canvas[offset + 1] = g;
                canvas[offset + 2] = b;
                canvas[offset + 3] = 255;
            }
        }
    }
}
