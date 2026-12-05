namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>elst（编辑列表）解析结果（当前仅支持单 entry 基础形态）。</summary>
/// <param name="MediaTime">媒体时间起点（媒体 timescale 单位；-1 表示空编辑）。</param>
/// <param name="SegmentDuration">编辑段呈现时长（影片 timescale 单位）。</param>
/// <param name="MediaRate">播放速率（16.16 定点；0x00010000=1.0 正常速率）。</param>
internal readonly record struct EditListEntry(long MediaTime, ulong SegmentDuration, int MediaRate);

/// <summary>
/// elst 解析（ISO/IEC 14496-12 第 8.6.6 节）：把媒体时间映射到呈现时间。
/// </summary>
/// <remarks>
/// <b>支持范围</b>：仅接受单 entry 且 media_rate=1.0 的形态（含 media_time 平移与
/// media_time=-1 的前置空编辑）；多 entry / 变速形态显式拒绝走回退——
/// 复杂编辑列表错译会造成整体音画偏移，宁拒不错。
/// </remarks>
internal static class EditListParser
{
    /// <summary>解析并校验 elst 载荷（超出上述支持范围即抛）。</summary>
    /// <param name="payload">elst box 载荷。</param>
    /// <exception cref="NotSupportedException">截断、多 entry、空 entry 或变速率。</exception>
    public static EditListEntry ParseSingleEntry(ReadOnlySpan<byte> payload)
    {
        var r = new Container.PayloadReader(payload);
        byte version = r.ReadFullBoxHeader();
        uint count = r.ReadU32();
        if (count != 1)
            throw new NotSupportedException($"elst 含 {count} 条编辑（首期仅支持单 entry），由回退处理。");
        ulong segmentDuration = r.ReadVersionedTime(version);
        long mediaTime = version == 1 ? r.ReadI64() : r.ReadI32();
        int mediaRate = r.ReadI32(); // 16.16 定点（整数部分 1 + 小数部分）
        if (mediaRate != 0x00010000)
            throw new NotSupportedException("elst media_rate 非 1.0（变速编辑首期不支持），由回退处理。");
        return new EditListEntry(mediaTime, segmentDuration, mediaRate);
    }
}