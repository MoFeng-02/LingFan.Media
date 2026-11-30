using LingFan.Media.Formats.MP4.Container;

namespace LingFan.Media.Formats.MP4.Tracks;

/// <summary>
/// 单条 trak 走读：tkhd / edts(elst) / mdia(mdhd/hdlr/minf/stbl)，逐 box 回填 <see cref="TrackModel"/>。
/// </summary>
/// <remarks>
/// trak 内 box 顺序按规范固定（tkhd -> edts? -> mdia），但本走读不依赖顺序，
/// 未知 box（tref/udta/meta 等）一律跳过。
/// </remarks>
internal static class TrackWalker
{
    /// <summary>trak 级小型元数据 box（tkhd/elst/mdhd/hdlr）载荷上限。</summary>
    private const int MaxMetaBytes = 64 * 1024;

    /// <summary>走读一条 trak。</summary>
    /// <param name="stream">媒体流。</param>
    /// <param name="trak">trak box 头。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解析出的轨道中间模型。</returns>
    /// <exception cref="NotSupportedException">必需 box 缺失或载荷损坏。</exception>
    public static async ValueTask<TrackModel> WalkAsync(IMediaStream stream, BoxHeader trak, CancellationToken ct)
    {
        var track = new TrackModel();
        bool hasTkhd = false, hasMdhd = false, hasHdlr = false, hasStbl = false;

        long end = trak.PayloadOffset + trak.PayloadLength;
        stream.Seek(trak.PayloadOffset, SeekOrigin.Begin);
        while (stream.Position < end)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, end, ct).ConfigureAwait(false);
            switch (box.Type)
            {
                case BoxTypes.Tkhd:
                    var tkhd = TrackHeaderParser.Parse(await BoxReader.ReadPayloadAsync(stream, box, MaxMetaBytes, ct).ConfigureAwait(false));
                    track.TrackId = tkhd.TrackId;
                    track.TrackDuration = tkhd.Duration;
                    track.DisplayWidth = tkhd.Width;
                    track.DisplayHeight = tkhd.Height;
                    track.RotationDegrees = tkhd.RotationDegrees;
                    hasTkhd = true;
                    break;
                case BoxTypes.Edts:
                    await WalkEditsAsync(stream, box, track, ct).ConfigureAwait(false);
                    break;
                case BoxTypes.Mdia:
                    (bool mdhd, bool hdlr, bool stbl) = await WalkMediaAsync(stream, box, track, ct).ConfigureAwait(false);
                    hasMdhd |= mdhd; hasHdlr |= hdlr; hasStbl |= stbl;
                    break;
            }
            BoxReader.SkipBox(stream, box);
        }

        if (!hasTkhd || !hasMdhd || !hasHdlr || !hasStbl)
            throw new NotSupportedException("trak 缺少必需 box（tkhd/mdia 内 mdhd/hdlr/stbl）。");
        return track;
    }

    /// <summary>edts 走读：首期仅接受单 elst（多 elst 拒绝）。</summary>
    private static async ValueTask WalkEditsAsync(IMediaStream stream, BoxHeader edts, TrackModel track, CancellationToken ct)
    {
        long end = edts.PayloadOffset + edts.PayloadLength;
        stream.Seek(edts.PayloadOffset, SeekOrigin.Begin);
        bool seen = false;
        while (stream.Position < end)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, end, ct).ConfigureAwait(false);
            if (box.Type == BoxTypes.Elst)
            {
                if (seen)
                    throw new NotSupportedException("edts 含多个 elst（首期仅支持单编辑列表），由回退处理。");
                var entry = EditListParser.ParseSingleEntry(await BoxReader.ReadPayloadAsync(stream, box, MaxMetaBytes, ct).ConfigureAwait(false));
                if (entry.MediaTime >= 0)
                    track.EditMediaTime = entry.MediaTime;
                else
                    track.EditEmptyDuration = entry.SegmentDuration; // 空编辑：呈现前置延迟，媒体自 0 起
                seen = true;
            }
            BoxReader.SkipBox(stream, box);
        }
    }

    /// <summary>mdia 走读：mdhd/hdlr 直读，minf 内只取 stbl。</summary>
    private static async ValueTask<(bool Mdhd, bool Hdlr, bool Stbl)> WalkMediaAsync(
        IMediaStream stream, BoxHeader mdia, TrackModel track, CancellationToken ct)
    {
        bool hasMdhd = false, hasHdlr = false, hasStbl = false;
        long end = mdia.PayloadOffset + mdia.PayloadLength;
        stream.Seek(mdia.PayloadOffset, SeekOrigin.Begin);
        while (stream.Position < end)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, end, ct).ConfigureAwait(false);
            switch (box.Type)
            {
                case BoxTypes.Mdhd:
                    var mdhd = MediaHeaderParser.Parse(await BoxReader.ReadPayloadAsync(stream, box, MaxMetaBytes, ct).ConfigureAwait(false));
                    track.MediaTimescale = mdhd.Timescale;
                    track.MediaDuration = mdhd.Duration;
                    track.Language = mdhd.Language;
                    hasMdhd = true;
                    break;
                case BoxTypes.Hdlr:
                    var payload = await BoxReader.ReadPayloadAsync(stream, box, MaxMetaBytes, ct).ConfigureAwait(false);
                    var r = new PayloadReader(payload);
                    r.ReadFullBoxHeader();
                    r.Skip(4); // pre_defined
                    track.HandlerType = r.ReadFourCC();
                    hasHdlr = true;
                    break;
                case BoxTypes.Minf:
                    hasStbl |= await WalkMediaInfoAsync(stream, box, track, ct).ConfigureAwait(false);
                    break;
            }
            BoxReader.SkipBox(stream, box);
        }
        return (hasMdhd, hasHdlr, hasStbl);
    }

    /// <summary>minf 走读：只消费 stbl，其余（vmhd/smhd/dinf 等）跳过。</summary>
    private static async ValueTask<bool> WalkMediaInfoAsync(IMediaStream stream, BoxHeader minf, TrackModel track, CancellationToken ct)
    {
        bool hasStbl = false;
        long end = minf.PayloadOffset + minf.PayloadLength;
        stream.Seek(minf.PayloadOffset, SeekOrigin.Begin);
        while (stream.Position < end)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, end, ct).ConfigureAwait(false);
            if (box.Type == BoxTypes.Stbl)
            {
                await SampleTableWalker.WalkAsync(stream, box, track, ct).ConfigureAwait(false);
                hasStbl = true;
            }
            BoxReader.SkipBox(stream, box);
        }
        return hasStbl;
    }
}