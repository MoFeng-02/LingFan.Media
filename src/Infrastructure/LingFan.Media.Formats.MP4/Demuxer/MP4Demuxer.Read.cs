using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.Formats.MP4.SampleTable;
using LingFan.Media.Formats.MP4.Tracks;

namespace LingFan.Media.Formats.MP4.Demuxer;

/// <summary>
/// MP4Demuxer 的顺序读取分部：多轨按 DTS 归并交付压缩 packet。
/// </summary>
internal sealed partial class MP4Demuxer
{
    /// <inheritdoc/>
    public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        var stream = RequireOpenStream();

        // 归并：取各轨游标处 DTS 最早者（时间已统一 ticks 域，跨轨可比）
        int best = -1;
        long bestDts = long.MaxValue;
        for (int i = 0; i < _videoTracks.Count; i++)
        {
            var track = _videoTracks[i];
            if (_cursors[i] >= track.Samples.Count) continue;
            long dts = ToTicks(track.Samples[_cursors[i]].Dts, track.Timescale);
            if (dts < bestDts) { bestDts = dts; best = i; }
        }
        if (best < 0) return null; // 全轨耗尽：流结束

        var vt = _videoTracks[best];
        SampleEntry sample = vt.Samples[_cursors[best]++];

        // 采样字节原样读出（拷贝路径：MediaPacket 独立拥有托管副本，无 dataOwner）
        var data = new byte[sample.Size];
        stream.Seek(sample.FileOffset, SeekOrigin.Begin);
        try
        {
            await BoxReader.ReadExactAsync(stream, data, ct).ConfigureAwait(false);
        }
        catch (NotSupportedException ex)
        {
            // 采样声明越过文件末：mdat 截断形态，显式拒绝不交付半包
            throw new NotSupportedException(
                $"采样读取越界（track={best}, offset={sample.FileOffset}, size={sample.Size}）：{ex.Message}", ex);
        }

        return new MediaPacket(
            vt.Track.Index,
            data,
            TimeSpan.FromTicks(ToTicks(sample.Pts, vt.Timescale) + vt.PtsOffsetTicks),
            TimeSpan.FromTicks(ToTicks(sample.Duration, vt.Timescale)),
            sample.IsSync);
    }

    /// <summary>媒体时间单位 → TimeSpan ticks（double 中转防长时长乘法溢出）。</summary>
    private static long ToTicks(long units, uint timescale)
        => (long)(units * ((double)TimeSpan.TicksPerSecond / timescale));
}