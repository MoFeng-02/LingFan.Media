using System.Buffers;
using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Demuxer;

/// <summary>
/// 读包分部：按轨道预读 + PTS 最小队头交错输出；读样缓冲容量不足时增长重读。
/// </summary>
internal sealed partial class OpenHarmonyDemuxer
{
    /// <summary>读包核心：补齐各轨道预读包，取 PTS 最小者交付（全轨道 EOS 时返回 null）。</summary>
    private MediaPacket? ReadPacketCore()
    {
        while (true)
        {
            // 补齐预读：每个未 EOS 且无预读包的轨道读一个采样。
            for (int i = 0; i < _readers.Count; i++)
            {
                if (_trackEos[i] || _pending[i] is not null) continue;
                _pending[i] = ReadOneSample(i);
                if (_pending[i] is null) _trackEos[i] = true;
            }

            // 取 PTS 最小的队头包（稳定交错；PTS 相同按轨道序）。
            int best = -1;
            for (int i = 0; i < _pending.Length; i++)
            {
                if (_pending[i] is null) continue;
                if (best < 0 || _pending[i]!.Timestamp < _pending[best]!.Timestamp) best = i;
            }
            if (best < 0) return null; // 全轨道 EOS

            var packet = _pending[best];
            _pending[best] = null;
            return packet;
        }
    }

    /// <summary>读一个采样；EOS 或不可恢复错误返回 null（错误记日志，不静默假装成功）。</summary>
    private MediaPacket? ReadOneSample(int readerIndex)
    {
        var reader = _readers[readerIndex];
        while (true)
        {
            var err = OhosAvDemuxer.OH_AVDemuxer_ReadSampleBuffer(_demuxer, (uint)reader.TrackIndex, reader.Buffer);
            if (err == OhosAvErrCode.NoMemory)
            {
                // 容量不足：增长后重读（ReadSampleBuffer 失败不推进游标）。
                reader.Grow(reader.Capacity * 2);
                continue;
            }
            if (err != OhosAvErrCode.Ok)
            {
                // 文档口径：读到流尾/解析失败返回非 Ok。区分不了 EOF 与坏帧时按轨道结束处理并留痕。
                _logger.LogDebug("[OHOS-DEMUX] 轨道 {Track} 读样结束：{Err}", reader.TrackIndex, err);
                return null;
            }

            if (OhosMediaCore.OH_AVBuffer_GetBufferAttr(reader.Buffer, out var attr) != OhosAvErrCode.Ok)
            {
                _logger.LogWarning("[OHOS-DEMUX] 轨道 {Track} 读缓冲属性失败，按轨道结束处理", reader.TrackIndex);
                return null;
            }

            if ((attr.Flags & (uint)OhosAvBufferFlags.Eos) != 0)
                return null;

            if (attr.Size <= 0) continue; // 空采样：跳过不产空包

            nint addr = OhosMediaCore.OH_AVBuffer_GetAddr(reader.Buffer);
            if (addr == nint.Zero)
            {
                _logger.LogWarning("[OHOS-DEMUX] 轨道 {Track} 缓冲地址为空，按轨道结束处理", reader.TrackIndex);
                return null;
            }

            // 拷出到 ArrayPool 租借缓冲：原生读样缓冲逐包复用，包数据必须独立拥有。
            byte[] data = ArrayPool<byte>.Shared.Rent(attr.Size);
            Marshal.Copy(addr + attr.Offset, data, 0, attr.Size);

            var ts = attr.Pts >= 0 ? TimeSpan.FromTicks(attr.Pts * 10) : TimeSpan.Zero;
            bool key = (attr.Flags & (uint)OhosAvBufferFlags.SyncFrame) != 0;
            var duration = TrackDurationHint(reader.TrackIndex);
            return new MediaPacket(reader.TrackIndex, data.AsMemory(0, attr.Size), ts, duration, key,
                dataOwner: new RentedBufferOwner(data));
        }
    }

    /// <summary>轨道包时长提示：视频按帧率推算（OHOS 读样不带时长键）；音频未知返回 Zero。</summary>
    private TimeSpan TrackDurationHint(int trackIndex)
    {
        foreach (var track in _tracks)
        {
            if (track.Index != trackIndex) continue;
            if (track.Type == TrackType.Video && track.VideoInfo is { FrameRate: > 0 } vi)
                return TimeSpan.FromSeconds(1.0 / vi.FrameRate);
            return TimeSpan.Zero;
        }
        return TimeSpan.Zero;
    }

    /// <summary>ArrayPool 租借缓冲的归还者：MediaPacket.Dispose 经 dataOwner 触发。</summary>
    private sealed class RentedBufferOwner : IDisposable
    {
        private byte[]? _buffer;
        public RentedBufferOwner(byte[] buffer) => _buffer = buffer;
        public void Dispose()
        {
            var buf = _buffer;
            _buffer = null;
            if (buf is not null) ArrayPool<byte>.Shared.Return(buf);
        }
    }
}