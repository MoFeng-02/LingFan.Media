using LingFan.Media.Formats.MP4.Container;

namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>
/// stsd（采样描述表）解析（ISO/IEC 14496-12 第 8.5.2 节）：提取首条目的编码类型、
/// 视频编码尺寸与解码器私有配置（avcC/hvcC 原始载荷，原样透传解码器）。
/// </summary>
/// <remarks>
/// <b>支持范围</b>：仅消费首条目（sample_description_index 恒 1 口径，与 stsc 解析一致）；
/// 多条目切换形态由回退处理。视频条目按 VisualSampleEntry 布局读宽高，
/// 其余条目类型（音频等）只记 FourCC 不解析内部布局。
/// </remarks>
internal static class StsdParser
{
    /// <summary>解析 stsd 载荷并回填轨道模型。</summary>
    /// <param name="payload">stsd box 载荷。</param>
    /// <param name="track">目标轨道（回填 SampleEntryType/CodedWidth/CodedHeight/CodecConfiguration）。</param>
    /// <exception cref="NotSupportedException">截断、空表或未知布局导致读取越界。</exception>
    public static void Parse(ReadOnlySpan<byte> payload, TrackModel track)
    {
        var r = new PayloadReader(payload);
        r.ReadFullBoxHeader();
        uint entryCount = r.ReadU32();
        if (entryCount == 0)
            throw new NotSupportedException("stsd 为空表（无采样描述）。");
        if (entryCount != 1)
            throw new NotSupportedException($"stsd 含 {entryCount} 条采样描述；当前仅支持单描述轨道。");

        // 条目本身也是 box：size(32) + format(32) + 条目体
        uint entrySize = r.ReadU32();
        uint format = r.ReadFourCC();
        if (entrySize < 8 || entrySize - 8 > (uint)r.Remaining)
            throw new NotSupportedException("stsd 首条目尺寸声明越界。");
        track.SampleEntryType = format;

        var body = r.ReadSpan((int)entrySize - 8);
        if (format is BoxTypes.Avc1 or BoxTypes.Avc3 or BoxTypes.Hev1 or BoxTypes.Hvc1)
            ParseVisualSampleEntry(body, track);
        // 非视频条目：当前不解析内部布局（音频轨解封装不在范围内，构建期会显式拒绝）
    }

    /// <summary>VisualSampleEntry 布局（第 12.1.3 节）：78 字节固定头后跟子 box（avcC/hvcC 等）。</summary>
    /// <param name="body">条目体（自 reserved[6] 起）。</param>
    /// <param name="track">目标轨道。</param>
    private static void ParseVisualSampleEntry(ReadOnlySpan<byte> body, TrackModel track)
    {
        var r = new PayloadReader(body);
        r.Skip(6 + 2);          // reserved[6] + data_reference_index
        r.Skip(2 + 2 + 12);     // pre_defined + reserved + pre_defined[3]
        track.CodedWidth = r.ReadU16();
        track.CodedHeight = r.ReadU16();
        r.Skip(4 + 4);          // horizresolution + vertresolution
        r.Skip(4);              // reserved
        r.Skip(2);              // frame_count
        r.Skip(32);             // compressorname（32 字节定长）
        r.Skip(2 + 2);          // depth + pre_defined(-1)

        // 子 box 扫描：只提取解码器配置，其余（btrt/pasp/colr 等）跳过
        while (r.Remaining >= 8)
        {
            uint size = r.ReadU32();
            uint type = r.ReadFourCC();
            if (size < 8 || size - 8 > (uint)r.Remaining)
                throw new NotSupportedException("stsd 视频条目子 box 尺寸越界。");
            var child = r.ReadSpan((int)size - 8);
            if (type is BoxTypes.AvcC or BoxTypes.HvcC)
                track.CodecConfiguration = child.ToArray();
        }
    }
}