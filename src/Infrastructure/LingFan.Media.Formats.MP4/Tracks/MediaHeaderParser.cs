namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>mdhd（媒体头）解析结果。</summary>
/// <param name="Timescale">媒体时间刻度（采样表时间戳的单位）。</param>
/// <param name="Duration">媒体时长（timescale 单位）。</param>
/// <param name="Language">ISO-639-2/T 三字母语言码；未声明（0）为 null。</param>
internal readonly record struct MediaHeader(uint Timescale, ulong Duration, string? Language);

/// <summary>
/// mdhd 解析（ISO/IEC 14496-12 第 8.8 节）：媒体 timescale 是 stts/ctts/elst 的统一时间单位。
/// </summary>
internal static class MediaHeaderParser
{
    /// <summary>解析 mdhd 载荷。</summary>
    /// <param name="payload">mdhd box 载荷（自 version 起）。</param>
    /// <exception cref="NotSupportedException">载荷截断或 timescale 为 0。</exception>
    public static MediaHeader Parse(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        byte version = r.ReadFullBoxHeader();
        r.Skip(version == 1 ? 16 : 8); // creation_time + modification_time
        uint timescale = r.ReadU32();
        ulong duration = r.ReadVersionedTime(version);
        ushort packedLanguage = r.ReadU16();
        if (timescale == 0)
            throw new NotSupportedException("mdhd timescale 为 0（损坏的媒体头）。");
        return new MediaHeader(timescale, duration, DecodeLanguage(packedLanguage));
    }

    /// <summary>解包 5bitx3 语言码（每字符 = 值 + 0x60）；0 表示未声明。</summary>
    /// <param name="packed">mdhd 的 16 位打包语言字段。</param>
    private static string? DecodeLanguage(ushort packed)
    {
        if (packed == 0) return null;
        Span<char> chars = stackalloc char[3];
        for (int i = 0; i < 3; i++)
        {
            int v = (packed >> (10 - i * 5)) & 0x1F;
            // 取值 1..26 对应 a..z；0（未声明）或越界值不构成合法语言码，整体按未声明处理。
            if (v < 1 || v > 26) return null;
            chars[i] = (char)(v + 0x60);
        }
        return new string(chars);
    }
}