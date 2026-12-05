using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Backends.FFmpeg.Demuxer;
using LingFan.Media.Formats.MP4.Demuxer;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mp4DemuxProbe;

/// <summary>
/// 逐包对账：自研 MP4 解封装 vs FFmpegDemuxer（libavformat 真值），
/// 同素材同视频轨逐包比对字节/PTS/KeyFrame，判据 = 0 不一致。
/// </summary>
/// <remarks>
/// <para>仅由 <c>--reconcile</c> 显式触发（会加载 FFmpeg 原生库作真值读取，
/// 与离线判据/纯度断言互不影响）。FFmpeg 输出只作行为真值，不参与实现。</para>
/// <para>时基换算：两侧 packet 时间戳均为 TimeSpan（各自 demuxer 已按流时基折算），
/// 直接比对；容差 1ms 吸收两侧浮点折算的舍入差（ticks 域整数运算 vs av_rescale）。</para>
/// </remarks>
internal static class ReconcileCases
{
    private static readonly TimeSpan PtsTolerance = TimeSpan.FromMilliseconds(1);

    /// <summary>对真实文件执行逐包对账，返回（通过数, 失败数）。</summary>
    /// <param name="path">MP4 文件路径。</param>
    public static async Task<(int Pass, int Fail)> RunAsync(string path)
    {
        int pass = 0, fail = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (ok) { pass++; Console.WriteLine($"[PASS] {name}"); }
            else { fail++; Console.WriteLine($"[FAIL] {name} {detail}"); }
        }

        // —— FFmpeg 真值侧：只取视频轨 packet（轨道索引按 VideoCodec 判定）——
        var ffFactory = new FFmpegDemuxerFactory(NullLoggerFactory.Instance,
            new FFmpegOptions { FFmpegLibraryPath = AppContext.BaseDirectory });
        var ffStream = new FileStreamAdapter(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, true));
        var ffDemux = ffFactory.Create(ffStream);
        var ffPackets = new List<(byte[] Data, TimeSpan Pts, bool Key)>();
        int ffVideoTrack = -1;
        try
        {
            await ffDemux.OpenAsync(ffStream);
            for (int i = 0; i < ffDemux.Tracks.Count; i++)
                if (ffDemux.Tracks[i].Type == TrackType.Video) { ffVideoTrack = i; break; }
            MediaPacket? p;
            while ((p = await ffDemux.ReadPacketAsync()) != null)
            {
                if (p.TrackIndex == ffVideoTrack)
                    ffPackets.Add((p.Data.ToArray(), p.Timestamp, p.KeyFrame));
                p.Dispose();
            }
        }
        finally
        {
            await ffDemux.DisposeAsync();
            ffStream.Close();
        }

        // —— 自研侧 ——
        var myStream = new FileStreamAdapter(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, true));
        var myDemux = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
        int mismatch = 0, myCount = 0;
        string firstDiff = "";
        try
        {
            await myDemux.OpenAsync(myStream);
            MediaPacket? p;
            while ((p = await myDemux.ReadPacketAsync()) != null)
            {
                if (myCount < ffPackets.Count)
                {
                    var truth = ffPackets[myCount];
                    bool sameBytes = p.Data.Span.SequenceEqual(truth.Data);
                    bool samePts = (p.Timestamp - truth.Pts).Duration() <= PtsTolerance;
                    bool sameKey = p.KeyFrame == truth.Key;
                    if (!sameBytes || !samePts || !sameKey)
                    {
                        mismatch++;
                        if (firstDiff.Length == 0)
                            firstDiff = $"#{myCount}: bytes={sameBytes}({p.Data.Length}/{truth.Data.Length}) " +
                                        $"pts={p.Timestamp}/{truth.Pts} key={p.KeyFrame}/{truth.Key}";
                    }
                }
                myCount++;
                p.Dispose();
            }
        }
        finally
        {
            await myDemux.DisposeAsync();
            myStream.Close();
        }

        Check("包数一致", myCount == ffPackets.Count, $"自研={myCount} FFmpeg={ffPackets.Count}");
        Check("逐包字节/PTS/KeyFrame零不一致", mismatch == 0 && myCount > 0,
            $"mismatch={mismatch} {firstDiff}");
        Console.WriteLine($"[RECONCILE] {Path.GetFileName(path)}: {myCount} 包对账，不一致 {mismatch}");
        return (pass, fail);
    }
}