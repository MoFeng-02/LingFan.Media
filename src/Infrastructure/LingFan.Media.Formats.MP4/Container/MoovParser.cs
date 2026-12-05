using LingFan.Media.Formats.MP4.Tracks;

namespace LingFan.Media.Formats.MP4.Container;

/// <summary>moov 走读产物：影片头 + 全部轨道中间模型。</summary>
/// <param name="Header">mvhd 影片头。</param>
/// <param name="Tracks">按容器出现序的轨道列表。</param>
internal sealed record MoovModel(MovieHeader Header, IReadOnlyList<TrackModel> Tracks);

/// <summary>
/// 顶层结构走读（ISO/IEC 14496-12 第 4.3 节）：ftyp 校验 -> 顶层 box 扫描 -> moov 内 mvhd/trak。
/// </summary>
/// <remarks>
/// <para><b>支持范围</b>：非分片 MP4/M4V/MOV（ftyp/moov/mdat 平铺）。检出 moof/sidx
/// 即显式拒绝（分片 MP4 由回退处理）；moov 缺失（仅 mdat 或损坏文件）同样拒绝。</para>
/// <para>顶层未知 box（free/udta/meta 等）跳过；moov 在 mdat 之后（非 faststart）正常支持——
/// 走读按 box 链推进，不假设 moov 前置。</para>
/// </remarks>
internal static class MoovParser
{
    /// <summary>顶层扫描并解析 moov。</summary>
    /// <param name="stream">媒体流（须可定位且长度已知）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>影片头与轨道模型。</returns>
    /// <exception cref="NotSupportedException">非 ISO BMFF、分片形态、moov 缺失或载荷损坏。</exception>
    public static async ValueTask<MoovModel> ParseAsync(IMediaStream stream, CancellationToken ct)
    {
        if (!stream.CanSeek)
            throw new NotSupportedException("自研 MP4 解封装要求可定位流（采样表索引依赖随机访问）。");
        long fileLength = stream.Length;
        if (fileLength < 8)
            throw new NotSupportedException("流长度不足以容纳 ISO BMFF box。");

        stream.Seek(0, SeekOrigin.Begin);
        bool hasFtyp = false;
        BoxHeader moov = default;
        bool hasMoov = false;

        while (stream.Position < fileLength)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, fileLength, ct).ConfigureAwait(false);
            switch (box.Type)
            {
                case BoxTypes.Ftyp:
                    hasFtyp = true;
                    break;
                case BoxTypes.Moov:
                    if (hasMoov)
                        throw new NotSupportedException("文件含多个 moov（损坏或多影片形态）。");
                    moov = box;
                    hasMoov = true;
                    break;
                case BoxTypes.Moof:
                case BoxTypes.Sidx:
                    throw new NotSupportedException("分片 MP4（moof/sidx）首期不支持，由回退处理。");
            }
            BoxReader.SkipBox(stream, box);
        }

        if (!hasFtyp)
            throw new NotSupportedException("缺少 ftyp box（非 ISO BMFF 文件）。");
        if (!hasMoov)
            throw new NotSupportedException("缺少 moov box（元数据缺失或文件损坏）。");

        return await ParseMoovAsync(stream, moov, ct).ConfigureAwait(false);
    }

    /// <summary>moov 内走读：mvhd 必需，trak 逐条解析，其余跳过。</summary>
    private static async ValueTask<MoovModel> ParseMoovAsync(IMediaStream stream, BoxHeader moov, CancellationToken ct)
    {
        MovieHeader header = default;
        bool hasMvhd = false;
        var tracks = new List<TrackModel>();

        long end = moov.PayloadOffset + moov.PayloadLength;
        stream.Seek(moov.PayloadOffset, SeekOrigin.Begin);
        while (stream.Position < end)
        {
            var box = await BoxReader.ReadHeaderAsync(stream, end, ct).ConfigureAwait(false);
            switch (box.Type)
            {
                case BoxTypes.Mvhd:
                    header = MovieHeaderParser.Parse(
                        await BoxReader.ReadPayloadAsync(stream, box, 64 * 1024, ct).ConfigureAwait(false));
                    hasMvhd = true;
                    break;
                case BoxTypes.Trak:
                    tracks.Add(await TrackWalker.WalkAsync(stream, box, ct).ConfigureAwait(false));
                    break;
                case BoxTypes.Moof:
                    throw new NotSupportedException("moov 内出现 moof（损坏结构）。");
            }
            BoxReader.SkipBox(stream, box);
        }

        if (!hasMvhd)
            throw new NotSupportedException("moov 缺少 mvhd（损坏的影片元数据）。");
        if (tracks.Count == 0)
            throw new NotSupportedException("moov 无任何 trak（空影片）。");
        return new MoovModel(header, tracks);
    }
}