using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidAudioDecoder 的 解码输入输出（DecodeAsync/FlushAsync/Reset/FeedInput/ReadOutput/DrainOutput/ReadOutputParams） 职责段（部分类，由 AndroidAudioDecoder.cs 按职责拆分，编译期等价）。
// 字段/ctor/Initialize 在主文件。
internal sealed partial class AndroidAudioDecoder
{
    /// <inheritdoc/>
    public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();

        if (packet is null) return new ValueTask<AudioFrame?>(ReadOutput());

        // 诊断节流：音频收包节奏（确认喂入是否到达解码器）。
        // Trace 级：音频线程为实时线程，周期性 Information 写 logcat（双 provider）可达数十 ms，
        // 会周期性延迟 Submit -> 设备欠载（音频咔哒 + 主时钟停走），调高日志级别即可查看。
        if ((_packetsFed % LogInterval) == 0)
            _logger.LogTrace("[ANDROID-AUD] 收包 #{Count} size={Size} pts={Pts:g}", _packetsFed, packet.Data.Length, packet.Timestamp);
        _packetsFed++;

        // 包所有权归调用方：Core 在 DecodeAsync 返回后立即释放原包。
        // 跨调用保留的必须是独立副本，绝不持有调用方包或其原生数据视图。
        _pendingInput.Enqueue(CopyPacket(packet));
        FeedInput();
        return new ValueTask<AudioFrame?>(ReadOutput());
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

        // 先排空待喂入队列
        FeedInput();

        // EOS 入队：输入槽满时先排空输出（释放输出->解码器消费输入->槽释放），带重试。
        // 单次尝试即放弃会让槽满时的 EOS 永远入不了队，尾段帧滞留在解码器。
        if (!_eosQueued)
        {
            for (int attempt = 0; attempt < 16 && !_eosQueued; attempt++)
            {
                FeedInput();
                int inIdx = _codec!.DequeueInputBuffer(2_000);
                if (inIdx >= 0)
                {
                    _codec.QueueInputBuffer(inIdx, 0, 0, 0, (MediaCodecBufferFlags)FlagEndOfStream);
                    _eosQueued = true;
                    break;
                }
                _ = DrainOutput(5_000); // 排空输出解锁解码器（产帧入 FIFO）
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
        while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        _pendingInput.Clear();
        _pendingFrames.Clear();
    }

    /// <summary>尽可能把待喂入包拷入解码器输入槽。</summary>
    private void FeedInput()
    {
        while (_pendingInput.Count > 0)
        {
            int idx = _codec!.DequeueInputBuffer(0);
            if (idx < 0)
            {
                // 暂无输入槽，保留包待下次。计数并限频告警：若此处长期阻塞，就会表现为
                // 「解码器收了包却不产帧 -> 主时钟停摆 -> 静音」，必须有可见性。
                _inputBlocked++;
                if (_inputBlocked == 1 || (_inputBlocked % 512) == 0)
                    _logger.LogWarning("[ANDROID-AUD] 输入槽满，喂入被阻（待喂={Pending}, 累计阻={Blk}, 已喂={Fed}）",
                        _pendingInput.Count, _inputBlocked, _inputQueued);
                break;
            }

            ByteBuffer? buf = _codec.GetInputBuffer(idx);
            if (buf is null)
            {
                // 先判空再出队：包保留在队首等待下次重试，任何分支都不得静默丢包。
                _inputBufferNull++;
                if (_inputBufferNull <= 8)
                    _logger.LogWarning(
                        "[ANDROID-AUD] GetInputBuffer({Idx}) 返回 null（共 {N} 次），保留该包待下次重试（绝不静默丢包）",
                        idx, _inputBufferNull);
                break;
            }

            // 先 Peek 不 Dequeue：只有确认能安全喂入才出队（先 Dequeue 再校验会让异常分支里的包在 finally 中被 Dispose 掉且无日志）。
            var pkt = _pendingInput.Peek();

            // 装不下就必须整包跳过、绝不能截断喂入：截断的 AAC 帧会让解码器解出残缺或错位的 PCM。
            if (buf.Remaining() < pkt.Data.Length)
            {
                _inputTruncated++;
                if (_inputTruncated <= 8)
                    _logger.LogWarning(
                        "[ANDROID-AUD] 输入 buffer 容量({Cap})小于包大小({Len})，跳过整包（绝不截断喂入，避免解码错位）",
                        buf.Remaining(), pkt.Data.Length);
                _pendingInput.Dequeue();
                pkt.Dispose();
                continue;
            }

            _pendingInput.Dequeue();
            try
            {
                int len = pkt.Data.Length;
                var mem = pkt.Data;
                if (MemoryMarshal.TryGetArray(mem, out ArraySegment<byte> seg) && seg.Array is not null)
                    buf.Put(seg.Array, seg.Offset, len);
                else
                    buf.Put(mem.ToArray(), 0, len);

                long ptsUs = pkt.Timestamp.Ticks > 0 ? pkt.Timestamp.Ticks / 10 : 0;
                _codec.QueueInputBuffer(idx, 0, len, ptsUs, (MediaCodecBufferFlags)0);
                _inputQueued++;
            }
            finally
            {
                pkt.Dispose();
            }
        }
    }

    private AudioFrame? ReadOutput()
    {
        if (_pendingFrames.Count > 0) return _pendingFrames.Dequeue();
        return DrainOutput(0);
    }

    private AudioFrame? DrainOutput(long timeoutUs)
    {
        _drainCalls++;
        // 规范：dequeue 用阻塞超时。非阻塞（0）会被解码器视为「当前无输出就绪」而恒返回 TRY_AGAIN，
        // 打断帧/采样交付（AAC 软解亦受影响）。与视频 Surface 路径同构，给一个正阻塞预算。
        if (timeoutUs <= 0) timeoutUs = 5_000;
        while (true)
        {
            var info = new AndroidMediaCodec.BufferInfo();
            int idx = _codec!.DequeueOutputBuffer(info, timeoutUs);
            if (idx == InfoTryAgainLater) { _drainTryAgain++; break; }
            if (idx == InfoOutputFormatChanged)
            {
                // 音频采样率/声道可能随流变化；重新读取输出格式（无参重载为 OutputFormat 属性）
                using var outFmt = _codec.OutputFormat;
                ReadOutputParams(outFmt);
                continue;
            }
            if (idx == InfoOutputBuffersChanged) continue;
            if (idx < 0) { _drainTryAgain++; break; }

            if (((int)info.Flags & FlagEndOfStream) != 0)
            {
                _codec.ReleaseOutputBuffer(idx, false);
                _eosOutputSeen = true; // DRAIN 完成判据
                break;
            }

            // 0 字节 buffer 仅承载 EOS/标记，无有效 PCM，丢弃
            if (info.Size <= 0)
            {
                _codec.ReleaseOutputBuffer(idx, false);
                continue;
            }

            AudioFrame frame;
            try
            {
                frame = ExtractFrame(idx, info);
            }
            finally
            {
                // 输出缓冲必须无条件归还：ExtractFrame 抛异常时若漏掉归还，该索引会被计入
                // client-held buffer，累计到上限后解码器不再产出任何输出。
                _codec.ReleaseOutputBuffer(idx, false);
            }
            _drainProduced++;
            _pendingFrames.Enqueue(frame);
        }

        // 周期性诊断（定位 audio 是否同样 dequeue 恒 TRY_AGAIN）。
        // Trace 级：音频线程为实时线程，周期性 Information 写 logcat（双 provider）可达数十 ms，
        // 会周期性延迟 Submit -> 设备欠载（音频咔哒 + 主时钟停走），调高日志级别即可查看。
        if ((_drainCalls % LogInterval) == 0)
            _logger.LogTrace(
                "[ANDROID-AUD] 诊断: 排空={Calls} tryAgain={Try} 累计产帧={Frames} 喂入={Fed} 阻塞={Blk} 待喂={Pending}",
                _drainCalls, _drainTryAgain, _drainProduced, _inputQueued, _inputBlocked, _pendingInput.Count);

        return _pendingFrames.Count > 0 ? _pendingFrames.Dequeue() : null;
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
