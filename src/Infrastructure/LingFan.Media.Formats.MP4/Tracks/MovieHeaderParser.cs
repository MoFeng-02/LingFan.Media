namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>mvhd（影片头）解析结果。</summary>
/// <param name="Timescale">影片时间刻度（每秒单位数）。</param>
/// <param name="Duration">影片总时长（timescale 单位；0xFFFFFFFF 等不确定值原样保留）。</param>
internal readonly record struct MovieHeader(uint Timescale, ulong Duration);

/// <summary>
/// mvhd 解析（ISO/IEC 14496-12 第 8.2.2 节）：version 决定 creation/modification 与 duration 位宽。
/// </summary>
internal static class MovieHeaderParser
{
    /// <summary>解析 mvhd 载荷。</summary>
    /// <param name="payload">mvhd box 载荷（自 version 起）。</param>
    /// <exception cref="NotSupportedException">载荷截断或 timescale 为 0。</exception>
    public static MovieHeader Parse(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        byte version = r.ReadFullBoxHeader();
        r.Skip(version == 1 ? 16 : 8); // creation_time + modification_time
        uint timescale = r.ReadU32();
        ulong duration = r.ReadVersionedTime(version);
        if (timescale == 0)
            throw new NotSupportedException("mvhd timescale 为 0（损坏的影片头）。");
        return new MovieHeader(timescale, duration);
    }
}