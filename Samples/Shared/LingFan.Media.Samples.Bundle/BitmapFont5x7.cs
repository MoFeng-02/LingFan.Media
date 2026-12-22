namespace LingFan.Media.Samples.Bundle;

/// <summary>
/// Tiny 5x7 bitmap font used to label contact sheet tiles without any third-party dependency.
/// Each glyph is five columns; bit 0 of each byte is the top row.
/// </summary>
public static class BitmapFont5x7
{
    private const int GlyphWidth = 5;
    private const int GlyphHeight = 7;
    private const int GlyphAdvance = 6;

    private static readonly Dictionary<char, byte[]> Glyphs = new()
    {
        ['0'] = new byte[] { 0x3E, 0x51, 0x49, 0x45, 0x3E },
        ['1'] = new byte[] { 0x00, 0x42, 0x7F, 0x40, 0x00 },
        ['2'] = new byte[] { 0x42, 0x61, 0x51, 0x49, 0x46 },
        ['3'] = new byte[] { 0x21, 0x41, 0x45, 0x4B, 0x31 },
        ['4'] = new byte[] { 0x18, 0x14, 0x12, 0x7F, 0x10 },
        ['5'] = new byte[] { 0x27, 0x45, 0x45, 0x45, 0x39 },
        ['6'] = new byte[] { 0x3C, 0x4A, 0x49, 0x49, 0x30 },
        ['7'] = new byte[] { 0x01, 0x71, 0x09, 0x05, 0x03 },
        ['8'] = new byte[] { 0x36, 0x49, 0x49, 0x49, 0x36 },
        ['9'] = new byte[] { 0x06, 0x49, 0x49, 0x29, 0x1E },
        ['A'] = new byte[] { 0x7E, 0x11, 0x11, 0x11, 0x7E },
        ['B'] = new byte[] { 0x7F, 0x49, 0x49, 0x49, 0x36 },
        ['C'] = new byte[] { 0x3E, 0x41, 0x41, 0x41, 0x22 },
        ['D'] = new byte[] { 0x7F, 0x41, 0x41, 0x22, 0x1C },
        ['E'] = new byte[] { 0x7F, 0x49, 0x49, 0x49, 0x41 },
        ['F'] = new byte[] { 0x7F, 0x09, 0x09, 0x09, 0x01 },
        ['G'] = new byte[] { 0x3E, 0x41, 0x49, 0x49, 0x7A },
        ['H'] = new byte[] { 0x7F, 0x08, 0x08, 0x08, 0x7F },
        ['I'] = new byte[] { 0x00, 0x41, 0x7F, 0x41, 0x00 },
        ['J'] = new byte[] { 0x20, 0x40, 0x41, 0x3F, 0x01 },
        ['K'] = new byte[] { 0x7F, 0x08, 0x14, 0x22, 0x41 },
        ['L'] = new byte[] { 0x7F, 0x40, 0x40, 0x40, 0x40 },
        ['M'] = new byte[] { 0x7F, 0x02, 0x0C, 0x02, 0x7F },
        ['N'] = new byte[] { 0x7F, 0x04, 0x08, 0x10, 0x7F },
        ['O'] = new byte[] { 0x3E, 0x41, 0x41, 0x41, 0x3E },
        ['P'] = new byte[] { 0x7F, 0x09, 0x09, 0x09, 0x06 },
        ['Q'] = new byte[] { 0x3E, 0x41, 0x51, 0x21, 0x5E },
        ['R'] = new byte[] { 0x7F, 0x09, 0x19, 0x29, 0x46 },
        ['S'] = new byte[] { 0x46, 0x49, 0x49, 0x49, 0x31 },
        ['T'] = new byte[] { 0x01, 0x01, 0x7F, 0x01, 0x01 },
        ['U'] = new byte[] { 0x3F, 0x40, 0x40, 0x40, 0x3F },
        ['V'] = new byte[] { 0x1F, 0x20, 0x40, 0x20, 0x1F },
        ['W'] = new byte[] { 0x3F, 0x40, 0x38, 0x40, 0x3F },
        ['X'] = new byte[] { 0x63, 0x14, 0x08, 0x14, 0x63 },
        ['Y'] = new byte[] { 0x07, 0x08, 0x70, 0x08, 0x07 },
        ['Z'] = new byte[] { 0x61, 0x51, 0x49, 0x45, 0x43 },
        ['#'] = new byte[] { 0x14, 0x7F, 0x14, 0x7F, 0x14 },
        ['.'] = new byte[] { 0x00, 0x00, 0x60, 0x00, 0x00 },
        [':'] = new byte[] { 0x00, 0x36, 0x36, 0x00, 0x00 },
        ['-'] = new byte[] { 0x08, 0x08, 0x08, 0x08, 0x08 },
        ['/'] = new byte[] { 0x20, 0x10, 0x08, 0x04, 0x02 },
        ['_'] = new byte[] { 0x40, 0x40, 0x40, 0x40, 0x40 },
        ['+'] = new byte[] { 0x08, 0x08, 0x3E, 0x08, 0x08 },
        ['='] = new byte[] { 0x14, 0x14, 0x14, 0x14, 0x14 },
        ['('] = new byte[] { 0x00, 0x1C, 0x22, 0x41, 0x00 },
        [')'] = new byte[] { 0x00, 0x41, 0x22, 0x1C, 0x00 },
        ['?'] = new byte[] { 0x02, 0x01, 0x51, 0x09, 0x06 },
    };

    /// <summary>Width in pixels of a string at the given scale.</summary>
    public static int MeasureWidth(string text, int scale)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return (text.Length * GlyphAdvance - 1) * scale;
    }

    /// <summary>Draws text into an RGBA32 canvas at the given top-left position.</summary>
    public static void DrawText(Span<byte> canvas, int canvasWidth, int canvasHeight, int x, int y, string text, int scale, byte r, byte g, byte b)
    {
        if (string.IsNullOrEmpty(text) || scale <= 0) return;
        int penX = x;
        foreach (char raw in text)
        {
            char ch = char.ToUpperInvariant(raw);
            if (ch == ' ')
            {
                penX += GlyphAdvance * scale;
                continue;
            }
            if (!Glyphs.TryGetValue(ch, out byte[]? glyph))
            {
                glyph = Glyphs['?'];
            }
            for (int col = 0; col < GlyphWidth; col++)
            {
                byte bits = glyph[col];
                for (int row = 0; row < GlyphHeight; row++)
                {
                    if (((bits >> row) & 1) == 0) continue;
                    for (int sy = 0; sy < scale; sy++)
                    {
                        int py = y + row * scale + sy;
                        if (py < 0 || py >= canvasHeight) continue;
                        for (int sx = 0; sx < scale; sx++)
                        {
                            int px = penX + col * scale + sx;
                            if (px < 0 || px >= canvasWidth) continue;
                            int offset = (py * canvasWidth + px) * 4;
                            canvas[offset] = r;
                            canvas[offset + 1] = g;
                            canvas[offset + 2] = b;
                            canvas[offset + 3] = 255;
                        }
                    }
                }
            }
            penX += GlyphAdvance * scale;
        }
    }
}
