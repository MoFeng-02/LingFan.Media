using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

/// <summary>
/// 有界内部队列与解码推进分部：待喂压缩包、待取 PCM 帧的数量与字节上限，
/// 输入喂入、输出排空，以及单包超过输入缓冲容量或解码停滞时的显式失败。
/// </summary>
internal sealed partial class AndroidAudioDecoder
{
    // 待喂压缩包上限（数量与字节双限）：输入槽不可用或解码停滞时把积压限制在固定窗口内，
    // 让上游有界包通道的容量继续代表真实积压；满时 DecodeAsync 驱动推进，不丢包。
    private const int MaxPendingInputPackets = 8;
    private const long MaxPendingInputBytes = 1024 * 1024;

    // 待取 PCM 帧上限（数量与字节双限）：输出侧暂不取帧时限制内存占用。
    private const int MaxPendingFrames = 8;
    private const long MaxPendingFrameBytes = 4 * 1024 * 1024;

    // 内部队列已满且解码器长时间零进展时的等待上限：超时抛出可观测异常，由 Core 管线转为 Faulted。
    // 该预算小于 Core 定位复位获取解码锁的 2s 等待上限，不会让 Reset 被长期占住。
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(1);

    // 推进解码时单次 dequeue 的阻塞等待预算（微秒）：给解码器墙钟时间，同时保持单次调用有界。
    private const long ProgressWaitUs = 5_000;
    private const long InputWaitUs = 5_000;

    private bool IsPendingFrameFull()
        => _pendingFrames.Count >= MaxPendingFrames || _pendingFrameBytes >= MaxPendingFrameBytes;

    private bool TryEnqueueInput(MediaPacket packet)
    {
        int length = packet.Data.Length;
        if (_pendingInput.Count >= MaxPendingInputPackets) return false;
        if (_pendingInputBytes + length > MaxPendingInputBytes) return false;
        _pendingInput.Enqueue(packet);
        _pendingInputBytes += length;
        return true;
    }

    private bool TryDrainDeferredInput()
    {
        if (_deferredInput is null) return false;
        if (!TryEnqueueInput(_deferredInput)) return false;
        _deferredInput = null;
        return true;
    }

    private void EnqueuePendingFrame(AudioFrame frame)
    {
        _pendingFrames.Enqueue(frame);
        _pendingFrameBytes += frame.Data.Length;
    }

    private AudioFrame DequeuePendingFrame()
    {
        var frame = _pendingFrames.Dequeue();
        _pendingFrameBytes -= frame.Data.Length;
        return frame;
    }

    /// <summary>在复制前校验单个压缩包能否被完整接收：超限即锁存并抛出不可恢复的数据错误。</summary>
    private void ValidateIncomingPacket(int length)
    {
        if (length > MaxPendingInputBytes)
            throw LatchFeedError(new InvalidDataException(
                $"Android 音频解码器待喂队列字节上限 {MaxPendingInputBytes} 字节，压缩包 {length} 字节无法完整接收。"));
        if (_inputBufferCapacity > 0 && length > _inputBufferCapacity)
            throw LatchFeedError(CreateInputBufferTooSmallException(length, _inputBufferCapacity));
    }

    private static InvalidDataException CreateInputBufferTooSmallException(int packetLength, int capacity)
        => new($"Android 音频解码器输入缓冲容量 {capacity} 字节，小于压缩包大小 {packetLength} 字节；拒绝截断或跳过该包。");

    private Exception LatchFeedError(Exception error)
    {
        _feedError ??= error;
        return _feedError;
    }

    private TimeoutException CreateStallException()
    {
        var error = new TimeoutException(
            $"Android 音频解码器内部队列已满（待喂 {_pendingInput.Count} 包/{_pendingInputBytes} 字节，"
            + $"待取 {_pendingFrames.Count} 帧/{_pendingFrameBytes} 字节），{StallTimeout.TotalMilliseconds:F0} ms 内无解码进展。");
        _feedError ??= error;
        return error;
    }

    /// <summary>尽可能把待喂入包拷入解码器输入槽；返回是否至少喂入一个包。</summary>
    /// <param name="waitUs">首次 DequeueInputBuffer 的阻塞等待预算（微秒），后续填充使用非阻塞。</param>
    private bool FeedInput(long waitUs)
    {
        bool fed = false;
        while (_pendingInput.Count > 0)
        {
            int idx = _codec!.DequeueInputBuffer(waitUs);
            waitUs = 0;
            if (idx < 0)
            {
                // 暂无输入槽，保留包待下次。计数并限频告警：若此处长期阻塞，就会表现为
                // 解码器收了包却不产帧，必须有可见性。
                _inputBlocked++;
                if (_inputBlocked == 1 || (_inputBlocked % 512) == 0)
                    _logger.LogWarning("[ANDROID-AUD] 输入槽满，喂入被阻（待喂={Pending}, 累计阻={Blk}, 已喂={Fed}）",
                        _pendingInput.Count, _inputBlocked, _inputQueued);
                break;
            }

            ByteBuffer? buf = _codec.GetInputBuffer(idx);
            if (buf is null)
            {
                // 先判空再出队：包保留在队首等待下次重试，不丢包。
                _inputBufferNull++;
                if (_inputBufferNull <= 8)
                    _logger.LogWarning(
                        "[ANDROID-AUD] GetInputBuffer({Idx}) 返回 null（共 {N} 次），保留该包待下次重试",
                        idx, _inputBufferNull);
                break;
            }

            // 先 Peek 不 Dequeue：只有确认能安全喂入才出队。
            var pkt = _pendingInput.Peek();
            int capacity = buf.Remaining();

            // 单个压缩包大于输入缓冲是不可恢复的媒体数据错误：截断喂入会让 AAC 帧残缺或错位，
            // 整包跳过则会让后续解码失去连续输入。出队释放该包并锁存错误，由 DecodeAsync 抛出。
            if (capacity < pkt.Data.Length)
            {
                _pendingInput.Dequeue();
                _pendingInputBytes -= pkt.Data.Length;
                var error = LatchFeedError(CreateInputBufferTooSmallException(pkt.Data.Length, capacity));
                pkt.Dispose();
                throw error;
            }
            _inputBufferCapacity = _inputBufferCapacity == 0
                ? capacity
                : Math.Min(_inputBufferCapacity, capacity);

            _pendingInput.Dequeue();
            _pendingInputBytes -= pkt.Data.Length;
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
                fed = true;
            }
            finally
            {
                pkt.Dispose();
            }
        }
        return fed;
    }

    /// <summary>把解码器就绪输出排入待取帧队列，达到上限即停止排空（不消费 FIFO）；返回是否释放/产出了输出。</summary>
    private bool DrainInto(long timeoutUs)
    {
        if (IsPendingFrameFull()) return false;

        bool progressed = false;
        _drainCalls++;
        // 规范：dequeue 用阻塞超时。非阻塞（0）会被解码器视为「当前无输出就绪」而恒返回 TRY_AGAIN，
        // 打断帧/采样交付（AAC 软解亦受影响）。给一个正阻塞预算，同时保证单次调用有界。
        if (timeoutUs <= 0) timeoutUs = ProgressWaitUs;
        while (!IsPendingFrameFull())
        {
            var info = new AndroidMediaCodec.BufferInfo();
            int idx = _codec!.DequeueOutputBuffer(info, timeoutUs);
            if (idx == InfoTryAgainLater) { _drainTryAgain++; break; }
            if (idx == InfoOutputFormatChanged)
            {
                // 音频采样率/声道可能随流变化；重新读取输出格式（无参重载为 OutputFormat 属性）
                using var outFmt = _codec.OutputFormat;
                ReadOutputParams(outFmt);
                progressed = true;
                continue;
            }
            if (idx == InfoOutputBuffersChanged) { progressed = true; continue; }
            if (idx < 0) { _drainTryAgain++; break; }

            if (((int)info.Flags & FlagEndOfStream) != 0)
            {
                _codec.ReleaseOutputBuffer(idx, false);
                _eosOutputSeen = true; // DRAIN 完成判据
                progressed = true;
                break;
            }

            // 0 字节 buffer 仅承载 EOS/标记，无有效 PCM，丢弃
            if (info.Size <= 0)
            {
                _codec.ReleaseOutputBuffer(idx, false);
                progressed = true;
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
            EnqueuePendingFrame(frame);
            progressed = true;
        }

        // 周期性诊断（定位 audio 是否同样 dequeue 恒 TRY_AGAIN）。
        // Trace 级：音频线程为实时线程，周期性 Information 写 logcat（双 provider）可达数十 ms，
        // 会周期性延迟 Submit -> 设备欠载（音频咔哒 + 主时钟停走），调高日志级别即可查看。
        if ((_drainCalls % LogInterval) == 0)
            _logger.LogTrace(
                "[ANDROID-AUD] 诊断: 排空={Calls} tryAgain={Try} 累计产帧={Frames} 喂入={Fed} 阻塞={Blk} 待喂={Pending} 待取={FramesPending}",
                _drainCalls, _drainTryAgain, _drainProduced, _inputQueued, _inputBlocked, _pendingInput.Count, _pendingFrames.Count);

        return progressed;
    }
}
