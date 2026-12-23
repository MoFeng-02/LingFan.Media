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
        SampleEntry sample = vt.Samples[_cursors[best]];

        // 采样字节租自共享池（ArrayPool）：高码率素材单包可达大对象堆阈值，逐包
        // new byte[] 会触发高频 Gen2 GC，停顿与解码/呈现线程争抢造成供帧抖动。
        // 所有权经 dataOwner 归还：MediaPacket.Dispose -> Return。
        // 先定位再租借：Seek 抛异常时不得留下未归还的池缓冲。
        stream.Seek(sample.FileOffset, SeekOrigin.Begin);
        int sampleSize = checked((int)sample.Size);
        var data = System.Buffers.ArrayPool<byte>.Shared.Rent(sampleSize);
        try
        {
            await BoxReader.ReadExactAsync(stream, new Memory<byte>(data, 0, sampleSize), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(data);
            if (ex is NotSupportedException)
                // 采样声明越过文件末：mdat 截断形态，显式拒绝不交付半包
                throw new NotSupportedException(
                    $"采样读取越界（track={best}, offset={sample.FileOffset}, size={sample.Size}）：{ex.Message}", ex);
            throw;
        }

        try
        {
            var packet = new MediaPacket(
                vt.Track.Index,
                new ReadOnlyMemory<byte>(data, 0, sampleSize),
                TimeSpan.FromTicks(checked(ToTicks(sample.Pts, vt.Timescale) + vt.PtsOffsetTicks)),
                TimeSpan.FromTicks(ToTicks(sample.Duration, vt.Timescale)),
                sample.IsSync,
                dataOwner: new PooledBufferOwner(data));
            _cursors[best]++;
            return packet;
        }
        catch
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(data);
            throw;
        }
    }

    /// <summary>ArrayPool 租借缓冲的归还所有者（MediaPacket.Dispose 级联调用）。</summary>
    private sealed class PooledBufferOwner : IDisposable
    {
        private byte[]? _buffer;
        public PooledBufferOwner(byte[] buffer) => _buffer = buffer;
        public void Dispose()
        {
            var b = Interlocked.Exchange(ref _buffer, null);
            if (b != null) System.Buffers.ArrayPool<byte>.Shared.Return(b);
        }
    }

    /// <summary>媒体时间单位 -> TimeSpan ticks（double 中转防长时长乘法溢出）。</summary>
    /// <param name="units">媒体时间单位数。</param>
    /// <param name="timescale">轨道 timescale（单位/秒）。</param>
    /// <exception cref="NotSupportedException">换算结果超出 TimeSpan 可表示范围。</exception>
    private static long ToTicks(long units, uint timescale)
    {
        double ticks = units * ((double)TimeSpan.TicksPerSecond / timescale);
        // double → long 的越界转换结果未定义，必须先在 double 域判界，否则会静默产出垃圾时间戳
        if (double.IsNaN(ticks) || ticks < TimeSpan.MinValue.Ticks || ticks > TimeSpan.MaxValue.Ticks)
            throw new NotSupportedException($"时间戳换算超出 TimeSpan 可表示范围（units={units}, timescale={timescale}）。");
        return (long)ticks;
    }
}