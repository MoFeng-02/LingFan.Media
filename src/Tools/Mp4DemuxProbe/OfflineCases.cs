using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.Formats.MP4.Demuxer;
using LingFan.Media.Formats.MP4.SampleTable;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mp4DemuxProbe;

/// <summary>
/// 离线判据：合成文件解析真值、采样表交叉校验拒绝、坏箱 fail-closed、读取/定位语义。
/// 期望值在用例中独立声明（不与被测实现共享推导），全部通过 exit=0。
/// </summary>
internal static class OfflineCases
{
    /// <summary>执行全部离线用例，返回（通过数, 失败数）。</summary>
    public static async Task<(int Pass, int Fail)> RunAsync()
    {
        int pass = 0, fail = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (ok) { pass++; Console.WriteLine($"[PASS] {name}"); }
            else { fail++; Console.WriteLine($"[FAIL] {name} {detail}"); }
        }

        // 1) FourCC 常量与运行期编码一致（防手写常量错位）
        Check("FourCC常量一致",
            BoxTypes.Ftyp == BoxTypes.FourCC("ftyp") && BoxTypes.Moov == BoxTypes.FourCC("moov")
            && BoxTypes.AvcC == BoxTypes.FourCC("avcC") && BoxTypes.Co64 == BoxTypes.FourCC("co64")
            && BoxTypes.HandlerVideo == BoxTypes.FourCC("vide") && BoxTypes.Stsz == BoxTypes.FourCC("stsz"));

        // 2) 最小合法文件：轨道/元数据/采样真值（timescale=1000, delta=100ms, 6 采样）
        {
            var demux = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
            await demux.OpenAsync(new MemoryStreamAdapter(MinimalMp4.Build(new MinimalMp4.Options())));
            var track = demux.Tracks[0];
            Check("最小文件轨道真值",
                demux.Tracks.Count == 1 && track.VideoCodec == VideoCodec.H264
                && track.VideoInfo!.Width == 320 && track.VideoInfo.Height == 240
                && demux.Metadata.Duration == TimeSpan.FromMilliseconds(600)
                && track.VideoInfo.TimeBase.Denominator == 1000
                && track.VideoInfo.CodecConfiguration.Length > 0,
                $"tracks={demux.Tracks.Count} dur={demux.Metadata.Duration}");

            // 3) 顺序读取：逐包字节/PTS/DTS 语义（ctts 正负 50ms 交替；size=4+i）
            bool readOk = true;
            string readDetail = "";
            for (int i = 0; i < 6; i++)
            {
                var packet = await demux.ReadPacketAsync();
                var expected = MinimalMp4.SampleBytes(i);
                long expectedPtsMs = i * 100 + (i % 2 == 0 ? 50 : -50);
                if (packet == null || !packet.Data.Span.SequenceEqual(expected)
                    || packet.Timestamp != TimeSpan.FromMilliseconds(expectedPtsMs)
                    || packet.Duration != TimeSpan.FromMilliseconds(100)
                    || packet.KeyFrame != (i % 3 == 0))
                {
                    readOk = false;
                    readDetail = $"i={i} pts={packet?.Timestamp} key={packet?.KeyFrame} len={packet?.Data.Length}";
                    packet?.Dispose();
                    break;
                }
                packet.Dispose();
            }
            Check("逐包字节与时间戳真值", readOk, readDetail);
            Check("流末返回null", await demux.ReadPacketAsync() == null);

            // 4) Seek：目标 350ms -> 之前最近关键帧 = 采样 3（PTS 300-50=250ms）
            bool seekAccepted = await demux.SeekAsync(TimeSpan.FromMilliseconds(350));
            var afterSeek = await demux.ReadPacketAsync();
            Check("Seek落最近前关键帧",
                seekAccepted && afterSeek?.Timestamp == TimeSpan.FromMilliseconds(250),
                $"accepted={seekAccepted} pts={afterSeek?.Timestamp}");
            afterSeek?.Dispose();
            await demux.DisposeAsync();
        }

        // 5) co64 + 无 ctts + 无 stss（全同步）+ 不整除 chunk（5 采样 / 每 chunk 2）
        {
            var demux = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
            await demux.OpenAsync(new MemoryStreamAdapter(MinimalMp4.Build(new MinimalMp4.Options(
                SampleCount: 5, SamplesPerChunk: 2, WithCtts: false, WithStss: false, UseCo64: true))));
            bool ok = true;
            for (int i = 0; i < 5; i++)
            {
                var p = await demux.ReadPacketAsync();
                if (p == null || !p.Data.Span.SequenceEqual(MinimalMp4.SampleBytes(i))
                    || p.Timestamp != TimeSpan.FromMilliseconds(i * 100) || !p.KeyFrame)
                { ok = false; p?.Dispose(); break; }
                p.Dispose();
            }
            Check("co64无ctts无stss全同步", ok);
            await demux.DisposeAsync();
        }

        // 6) elst media_time=100：PTS 整体平移 -100ms（采样 0：50->-50ms）
        {
            var demux = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
            await demux.OpenAsync(new MemoryStreamAdapter(MinimalMp4.Build(new MinimalMp4.Options(EditMediaTime: 100))));
            var p = await demux.ReadPacketAsync();
            Check("elst平移PTS", p?.Timestamp == TimeSpan.FromMilliseconds(-50), $"pts={p?.Timestamp}");
            p?.Dispose();
            await demux.DisposeAsync();
        }

        // 7) 坏箱 fail-closed 组
        async Task<bool> RejectsAsync(byte[] data)
        {
            try
            {
                var d = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
                await d.OpenAsync(new MemoryStreamAdapter(data));
                await d.DisposeAsync();
                return false;
            }
            catch (NotSupportedException) { return true; }
        }

        byte[] good = MinimalMp4.Build(new MinimalMp4.Options());
        Check("截断文件拒绝", await RejectsAsync(good[..(good.Length / 2)]));
        Check("缺ftyp拒绝", await RejectsAsync(good[20..]));
        {
            var f = new Mp4Builder();
            f.Box("ftyp", b => b.FourCC("isom").U32(0x200).FourCC("isom"));
            f.Box("moof", b => b.Zeros(8));
            Check("分片moof拒绝", await RejectsAsync(f.ToArray()));
        }
        {
            var f = new Mp4Builder();
            f.Box("ftyp", b => b.FourCC("isom").U32(0x200).FourCC("isom"));
            f.Box("mdat", b => b.Zeros(16));
            Check("缺moov拒绝", await RejectsAsync(f.ToArray()));
        }
        {
            // box size 越界：ftyp 声明长度超出文件末
            var f = new Mp4Builder();
            f.U32(9999).FourCC("ftyp").Zeros(12);
            Check("box越界拒绝", await RejectsAsync(f.ToArray()));
        }
        {
            // box size 小于头长
            var f = new Mp4Builder();
            f.U32(4).FourCC("ftyp").Zeros(12);
            Check("size小于头拒绝", await RejectsAsync(f.ToArray()));
        }

        // 8) largesize box 头解析
        {
            var f = new Mp4Builder();
            f.LargeBox("free", b => b.Zeros(24));
            var stream = new MemoryStreamAdapter(f.ToArray());
            var header = await BoxReader.ReadHeaderAsync(stream, stream.Length, default);
            Check("largesize头解析", header.PayloadLength == 24 && header.TotalLength == 40);
        }

        // 9) 采样表交叉校验：stts 总数与 stsz 不一致 -> 拒绝
        {
            bool threw = false;
            try
            {
                SampleIndexBuilder.Build(
                    new[] { new SttsEntry(5, 100) }, null,
                    new[] { new StscEntry(1, 6) },
                    new uint[] { 4, 5, 6, 7, 8, 9 },
                    new ulong[] { 0 }, null);
            }
            catch (NotSupportedException) { threw = true; }
            Check("stts与stsz不一致拒绝", threw);
        }

        // 10) stsc 展开与 stsz 不一致 -> 拒绝
        {
            bool threw = false;
            try
            {
                SampleIndexBuilder.Build(
                    new[] { new SttsEntry(6, 100) }, null,
                    new[] { new StscEntry(1, 4) },
                    new uint[] { 4, 5, 6, 7, 8, 9 },
                    new ulong[] { 0 }, null);
            }
            catch (NotSupportedException) { threw = true; }
            Check("stsc与stsz不一致拒绝", threw);
        }

        // 11) stss 序号越界 -> 拒绝
        {
            bool threw = false;
            try
            {
                SampleIndexBuilder.Build(
                    new[] { new SttsEntry(2, 100) }, null,
                    new[] { new StscEntry(1, 2) },
                    new uint[] { 4, 5 }, new ulong[] { 0 }, new uint[] { 3 });
            }
            catch (NotSupportedException) { threw = true; }
            Check("stss越界拒绝", threw);
        }

        // 12) 未打开调用语义：Read 抛 InvalidOperationException，Seek 返回 false
        {
            var d = new MP4Demuxer(NullLogger<MP4Demuxer>.Instance);
            bool readThrew = false;
            try { await d.ReadPacketAsync(); }
            catch (InvalidOperationException) { readThrew = true; }
            bool seekFalse = !await d.SeekAsync(TimeSpan.Zero);
            Check("未打开调用语义", readThrew && seekFalse);
            await d.DisposeAsync();
        }

        return (pass, fail);
    }
}