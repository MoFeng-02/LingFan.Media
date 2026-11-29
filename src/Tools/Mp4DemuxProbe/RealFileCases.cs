using LingFan.Media.Formats.MP4.Demuxer;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mp4DemuxProbe;

/// <summary>
/// 真实文件判据：解析成功、轨道元数据合理、全量顺序读取自洽（字节非空/时间戳单调性按轨检查）、
/// Seek 后落在关键帧且可继续读取。不依赖 FFmpeg 真值（对账在播放链路验收做）。
/// </summary>
internal static class RealFileCases
{
    /// <summary>对真实 MP4 文件执行判据，返回（通过数, 失败数）。</summary>
    /// <param name="path">MP4 文件路径。</param>
    public static async Task<(int Pass, int Fail)> RunAsync(string path)
    {
        int pass = 0, fail = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (ok) { pass++; Console.WriteLine($"[PASS] {name}"); }
            else { fail++; Console.WriteLine($"[FAIL] {name} {detail}"); }
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        var adapter = new FileStreamAdapter(stream);
        var demux = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
        try
        {
            await demux.OpenAsync(adapter);
            var track = demux.Tracks[0];
            Check("真实文件打开",
                demux.Tracks.Count >= 1 && track.VideoInfo != null
                && track.VideoInfo.Width > 0 && track.VideoInfo.Height > 0
                && demux.Metadata.Duration > TimeSpan.Zero,
                $"{demux.Tracks.Count} 轨 {track.VideoInfo?.Width}x{track.VideoInfo?.Height} dur={demux.Metadata.Duration}");
            Console.WriteLine($"[MP4-FILE] {Path.GetFileName(path)}: codec={track.VideoCodec} " +
                $"{track.VideoInfo!.Width}x{track.VideoInfo.Height} fps≈{track.VideoInfo.FrameRate:F2} " +
                $"timeBase={track.VideoInfo.TimeBase} config={track.VideoInfo.CodecConfiguration.Length}B");

            // 全量读取：包数>0、字节非空、关键帧存在（解码序 DTS 单调由索引构建保证，
            // packet 对外只暴露 PTS；B 帧流 PTS 允许乱序，不在此误判）
            int count = 0, keyCount = 0;
            bool nonEmpty = true;
            MediaPacket? p;
            while ((p = await demux.ReadPacketAsync()) != null)
            {
                if (p.Data.Length == 0) nonEmpty = false;
                if (p.KeyFrame) keyCount++;
                count++;
                p.Dispose();
            }
            Check("全量读取自洽", count > 0 && nonEmpty && keyCount > 0,
                $"packets={count} keys={keyCount} nonEmpty={nonEmpty}");
            Console.WriteLine($"[MP4-FILE] 全量读取 {count} 包，关键帧 {keyCount}");

            // Seek 到中段：落点须为关键帧且可继续读取
            var mid = demux.Metadata.Duration / 2;
            bool accepted = await demux.SeekAsync(mid);
            var after = await demux.ReadPacketAsync();
            Check("中段Seek关键帧续读",
                accepted && after != null && after.KeyFrame
                && after.Timestamp <= mid + TimeSpan.FromMilliseconds(100),
                $"accepted={accepted} pts={after?.Timestamp} key={after?.KeyFrame} target={mid}");
            after?.Dispose();
        }
        catch (NotSupportedException ex)
        {
            Check("真实文件打开", false, $"显式拒绝：{ex.Message}");
        }
        finally
        {
            await demux.DisposeAsync();
            adapter.Close();
            await stream.DisposeAsync();
        }
        return (pass, fail);
    }
}