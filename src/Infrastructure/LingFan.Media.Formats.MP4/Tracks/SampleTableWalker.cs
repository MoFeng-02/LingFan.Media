using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.Formats.MP4.SampleTable;

namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>
/// stbl（采样表容器）走读：收集各子表载荷 -> 解析 -> 交叉展开为 <see cref="SampleIndex"/>。
/// </summary>
/// <remarks>
/// stts/stsc/stsz/(stco|co64) 四表必需，缺一拒绝；ctts/stss 可选。
/// 子表载荷上限 <see cref="MaxTableBytes"/>：损坏声明不得引发超大分配。
/// </remarks>
internal static class SampleTableWalker
{
    /// <summary>单张采样表载荷上限（16 MiB；正常轨道的表远小于此）。</summary>
    private const int MaxTableBytes = 16 * 1024 * 1024;

    /// <summary>走读 stbl 子 box 并构建采样索引，回填轨道模型。</summary>
    /// <param name="stream">媒体流。</param>
    /// <param name="stbl">stbl box 头。</param>
    /// <param name="track">目标轨道。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="NotSupportedException">必需子表缺失、载荷损坏或表间不一致。</exception>
    public static async ValueTask WalkAsync(IMediaStream stream, BoxHeader stbl, TrackModel track, CancellationToken ct)
    {
        byte[]? stsd = null, stts = null, ctts = null, stsc = null, stsz = null, stss = null;
        byte[]? stco = null, co64 = null;

        long end = stbl.PayloadOffset + stbl.PayloadLength;
        stream.Seek(stbl.PayloadOffset, SeekOrigin.Begin);
        while (stream.Position < end)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, end, ct).ConfigureAwait(false);
            switch (box.Type)
            {
                case BoxTypes.Stsd: stsd = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Stts: stts = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Ctts: ctts = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Stsc: stsc = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Stsz: stsz = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Stco: stco = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Co64: co64 = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
                case BoxTypes.Stss: stss = await BoxReader.ReadPayloadAsync(stream, box, MaxTableBytes, ct).ConfigureAwait(false); break;
            }
            BoxReader.SkipBox(stream, box);
        }

        if (stsd == null || stts == null || stsc == null || stsz == null || (stco == null && co64 == null))
            throw new NotSupportedException("stbl 缺少必需子表（stsd/stts/stsc/stsz/stco|co64）。");
        if (stco != null && co64 != null)
            throw new NotSupportedException("stbl 同时含 stco 与 co64（规范要求二选一）。");

        StsdParser.Parse(stsd, track);
        var chunkOffsets = stco != null
            ? LayoutTableParsers.ParseStco(stco)
            : LayoutTableParsers.ParseCo64(co64!);
        track.Samples = SampleIndexBuilder.Build(
            TimeTableParsers.ParseStts(stts),
            ctts == null ? null : TimeTableParsers.ParseCtts(ctts),
            TimeTableParsers.ParseStsc(stsc),
            LayoutTableParsers.ParseStsz(stsz),
            chunkOffsets,
            stss == null ? null : LayoutTableParsers.ParseStss(stss),
            stream.Length);
    }
}