using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidAudioDecoder 的 解码输入输出（DecodeAsync/FlushAsync/Reset/ReadOutput/DrainOutput/ReadOutputParams） 职责段（部分类，由 AndroidAudioDecoder.cs 按职责拆分，编译期等价）。
// 队列上限、喂入与排空见 AndroidAudioDecoder.Queue.cs；字段/ctor/Initialize 在主文件。
internal sealed partial class AndroidAudioDecoder
{
    /// <inheritdoc/>
    public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        if (_feedError is not null) throw _feedError;

        if (packet is null) return new ValueTask<AudioFrame?>(ReadOutput());

        // 诊断节流：音频收包节奏（确认喂入是否到达解码器）。
        // Trace 级：音频线程为实时线程，周期性 Information 写 logcat（双 provider）可达数十 ms，
        // 会周期性延迟 Submit -> 设备欠载（音频咔哒 + 主时钟停走），调高日志级别即可查看。
        if ((_packetsFed % LogInterval) == 0)
            _logger.LogTrace("[ANDROID-AUD] 收包 #{Count} size={Size} pts={Pts:g}", _packetsFed, packet.Data.Length, packet.Timestamp);
        _packetsFed++;

        // 单包先于复制校验：超过已观测输入缓冲容量或待喂队列字节上限的包是不可恢复的媒体数据错误。
        ValidateIncomingPacket(packet.Data.Length);

        // 包所有权归调用方：Core 在 DecodeAsync 返回后立即释放原包。
        // 跨调用保留的必须是独立副本，绝不持有调用方包或其原生数据视图。
        var copy = CopyPacket(packet);
        AudioFrame? reserved = null;
        try
        {
            long stallStart = System.Diagnostics.Stopwatch.GetTimestamp();
            while (true)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_feedError is not null) throw _feedError;

                // 先尽量把已有待喂包送入输入槽，腾出待喂队列容量。
                FeedInput(0);
                bool movedDeferred = TryDrainDeferredInput();

                if (_deferredInput is null)
                {
                    if (TryEnqueueInput(copy))
                    {
                        copy = null;
                    }
                    else
                    {
                        // 队列满：新包进入单包交接槽，总存储仍受上限约束。
                        _deferredInput = copy;
                        copy = null;
                    }
                }
                else if (TryEnqueueInput(copy))
                {
                    copy = null;
                }

                if (copy is null)
                {
                    // 新包已拷入自有存储（待喂队列或交接槽）：返回至多一帧给调用方。
                    FeedInput(0);
                    AudioFrame? frame = reserved ?? ReadOutput();
                    return new ValueTask<AudioFrame?>(frame);
                }

                // 待喂队列与交接槽都满：驱动解码器推进以腾出容量，不丢包。
                // 待取帧队列满时先保留队首帧，腾出一个槽位继续排空输出、归还解码器缓冲。
                bool tookReserved = false;
                if (reserved is null && IsPendingFrameFull() && _pendingFrames.Count > 0)
                {
                    reserved = DequeuePendingFrame();
                    tookReserved = true;
                }

                bool progressed = DrainInto(ProgressWaitUs);
                progressed |= FeedInput(InputWaitUs);
                movedDeferred |= TryDrainDeferredInput();

                if (progressed || movedDeferred || tookReserved)
                    stallStart = System.Diagnostics.Stopwatch.GetTimestamp();
                else if (System.Diagnostics.Stopwatch.GetElapsedTime(stallStart) >= StallTimeout)
                    throw CreateStallException();
            }
        }
        catch
        {
            copy?.Dispose();
            reserved?.Dispose();
            throw;
        }
    }

    /// <summary>把调用方包拷为解码器自有副本（托管数据、无原生所有者）：
    /// 调用方在 DecodeAsync 返回后释放原包，跨调用保留必须独立副本。</summary>
    private static MediaPacket CopyPacket(MediaPacket packet)
        => new(packet.TrackIndex, packet.Data.ToArray(), packet.Timestamp, packet.Duration, packet.KeyFrame);

    /// <inheritdoc/>
    public ValueTask<AudioFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        if (_feedError is not null) throw _feedError;

        // 先排空待喂入队列（含交接槽）。
        FeedInput(0);
        TryDrainDeferredInput();

        // EOS 入队：输入槽满时先排空输出（释放输出->解码器消费输入->槽释放），带重试。
        // 单次尝试即放弃会让槽满时的 EOS 永远入不了队，尾段帧滞留在解码器。
        // 待喂队列未排空前不入 EOS，否则剩余包永远进不了解码器。
        if (!_eosQueued)
        {
            for (int attempt = 0; attempt < 16 && !_eosQueued; attempt++)
            {
                FeedInput(0);
                TryDrainDeferredInput();
                if (_pendingInput.Count > 0 || _deferredInput is not null)
                {
                    // 只排空入队、不消费 FIFO：产出的帧留给下方 DrainOutput 按序交出，不丢弃。
                    DrainInto(5_000);
                    continue;
                }

                int inIdx = _codec!.DequeueInputBuffer(2_000);
                if (inIdx >= 0)
                {
                    _codec.QueueInputBuffer(inIdx, 0, 0, 0, (MediaCodecBufferFlags)FlagEndOfStream);
                    _eosQueued = true;
                    break;
                }
                DrainInto(5_000); // 排空输出解锁解码器（产帧入有界 FIFO）
            }
        }

        return new ValueTask<AudioFrame?>(DrainOutput(_eosQueued && !_eosOutputSeen ? 40_000 : 10_000));
    }

    /// <inheritdoc/>
    public void Reset()
    {
        if (_codec is null) return;
        _codec.Flush();
        _eosQueued = false;
        _eosOutputSeen = false;
        _feedError = null;
        _deferredInput?.Dispose();
        _deferredInput = null;
        while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        _pendingInput.Clear();
        _pendingFrames.Clear();
        _pendingInputBytes = 0;
        _pendingFrameBytes = 0;
    }

    private AudioFrame? ReadOutput()
    {
        if (_pendingFrames.Count > 0) return DequeuePendingFrame();
        DrainInto(ProgressWaitUs);
        return _pendingFrames.Count > 0 ? DequeuePendingFrame() : null;
    }

    private AudioFrame? DrainOutput(long timeoutUs)
    {
        DrainInto(timeoutUs);
        return _pendingFrames.Count > 0 ? DequeuePendingFrame() : null;
    }

    private void ReadOutputParams(MediaFormat outFmt)
    {
        if (outFmt.ContainsKey(MediaFormat.KeySampleRate))
            _outputSampleRate = outFmt.GetInteger(MediaFormat.KeySampleRate);
        if (outFmt.ContainsKey(MediaFormat.KeyChannelCount))
            _outputChannels = outFmt.GetInteger(MediaFormat.KeyChannelCount);
        // KeyPcmEncoding 为 API 24+：低版本无此键，保持当前 _sampleFormat。
        if (OperatingSystem.IsAndroidVersionAtLeast(24) && outFmt.ContainsKey(MediaFormat.KeyPcmEncoding))
        {
            var sf = AndroidCodecMaps.PcmEncodingToSampleFormat(outFmt.GetInteger(MediaFormat.KeyPcmEncoding));
            if (sf is not null) _sampleFormat = sf.Value;
        }
    }
}
