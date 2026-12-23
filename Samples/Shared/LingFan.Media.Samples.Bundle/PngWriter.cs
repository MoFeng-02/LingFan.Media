using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace LingFan.Media.Samples.Bundle;

/// <summary>Minimal dependency-free PNG writer for RGBA32 pixels (color type 6, no row filter).</summary>
public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

    /// <summary>Encodes RGBA32 pixels as a PNG file; the pixel span must hold at least width * height * 4 bytes.</summary>
    public static void EncodeRgba(string path, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "PNG dimensions must be positive.");
        if (rgba.Length < width * height * 4) throw new ArgumentException("Pixel buffer is smaller than width * height * 4.", nameof(rgba));

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        fs.Write(Signature);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 0x08; // bit depth
        ihdr[9] = 0x06; // color type: RGBA
        WriteChunk(fs, "IHDR", ihdr);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[width * 4 + 1];
            row[0] = 0; // filter type: None
            for (int y = 0; y < height; y++)
            {
                rgba.Slice(y * width * 4, width * 4).CopyTo(row.AsSpan(1));
                zlib.Write(row);
            }
        }
        WriteChunk(fs, "IDAT", compressed.ToArray());
        WriteChunk(fs, "IEND", Array.Empty<byte>());
    }

    private static void WriteChunk(Stream fs, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        fs.Write(length);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        fs.Write(typeBytes);
        fs.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(typeBytes, data));
        fs.Write(crc);
    }

    private static uint Crc(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in type) crc = (crc >> 8) ^ CrcTable[(crc ^ b) & 0xFF];
        foreach (byte b in data) crc = (crc >> 8) ^ CrcTable[(crc ^ b) & 0xFF];
        return crc ^ 0xFFFFFFFF;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }
}
