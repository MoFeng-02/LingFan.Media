using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
// 本后端命名空间段为 ...MediaCodec，会遮蔽类型 Android.Media.MediaCodec -> 用不撞名的别名。
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

/// <summary>
/// 输入喂入分部：有界待喂队列 -> 解码器输入槽（含排空后补喂）；不截断、不跳过压缩包，
/// 单个包超过输入缓冲容量时抛出带包大小与缓冲容量上下文的不可恢复错误。
/// </summary>
internal sealed partial class AndroidVideoDecoder
{
    private readonly Queue<MediaPacket> _pendingInput = new();
    private MediaPacket? _deferredInput;   // 待喂队列满时接收的单个交接包（总上界为队列上限 + 1）
    private long _pendingInputBytes;
    private int _inputBufferCapacity;      // 已观测到的输入缓冲最小容量（字节），用于入队前校验单包大小
    private Exception? _feedError;         // 不可恢复的喂入/停滞故障：锁存后每次调用都抛出，Reset 清除

    // 待喂压缩包上限（数量与字节双限）：输入槽不可用或解码停滞时把积压限制在固定窗口内，
    // 让上游有界包通道的容量继续代表真实积压；满时 DecodeAsync 驱动推进，不丢包。
    private const int MaxPendingInputPackets = 8;
    private const long MaxPendingInputBytes = 16L * 1024 * 1024;

    // 内部队列已满且解码器长时间零进展时的等待上限：超时抛出可观测异常，由 Core 管线转为 Faulted。
    // 该预算小于 Core 定位复位获取解码锁的 2s 等待上限，不会让 Reset 被长期占住。
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(1);

    // 推进解码时单次 dequeue 的阻塞等待预算（微秒）：给解码器墙钟时间，同时保持单次调用有界。
    private const long ProgressWaitUs = 5_000;
    private const long InputWaitUs = 5_000;

    private int _inputQueued;              // 实际入队的输入缓冲数（vs 仅收包）
    private long _inputDequeueBlocked;     // dequeueInputBuffer 返回 -1 的次数（输入槽满）
    private long _inputBufferNull;         // GetInputBuffer 返回 null 的次数（异常，包保留重试）
    private long _postDrainFed;            // 「排空后补喂」实际入队的包数（>0 证明补喂路径生效）
    private long _postDrainCalls;          // 「排空后补喂」的调用次数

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

    /// <summary>在复制前校验单个压缩包能否被完整接收：超限即锁存并抛出不可恢复的数据错误。</summary>
    private void ValidateIncomingPacket(int length)
    {
        if (length > MaxPendingInputBytes)
            throw LatchFeedError(new InvalidDataException(
                $"Android 视频解码器待喂队列字节上限 {MaxPendingInputBytes} 字节，压缩包 {length} 字节无法完整接收。"));
        if (_inputBufferCapacity > 0 && length > _inputBufferCapacity)
            throw LatchFeedError(CreateInputBufferTooSmallException(length, _inputBufferCapacity));
    }

    private static InvalidDataException CreateInputBufferTooSmallException(int packetLength, int capacity)
        => new($"Android 视频解码器输入缓冲容量 {capacity} 字节，小于压缩包大小 {packetLength} 字节；拒绝截断或跳过该包。");

    private Exception LatchFeedError(Exception error)
    {
        _feedError ??= error;
        return _feedError;
    }

    private TimeoutException CreateStallException()
    {
        var error = new TimeoutException(
            $"Android 视频解码器内部队列已满（待喂 {_pendingInput.Count} 包/{_pendingInputBytes} 字节，"
            + $"待取 {_pendingFrames.Count} 帧/{_bufferedFrameBytes} 字节），{StallTimeout.TotalMilliseconds:F0} ms 内无解码进展。");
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
                // 输入槽暂满：保留包待下次。诊断判定「未入队」而非常见的「入队不出帧」。
                _inputDequeueBlocked++;
                if (_inputDequeueBlocked == 1 || (_inputDequeueBlocked % 256) == 0)
                    _logger.LogWarning("[ANDROID-VID] 输入槽满，喂入被阻（pending={Pending}, 累计阻 {Blk}）, dequeueOut={Out}",
                        _pendingInput.Count, _inputDequeueBlocked, _drainDequeued);
                break;
            }

            ByteBuffer? buf = _codec.GetInputBuffer(idx);
            if (buf is null)
            {
                _inputBufferNull++;
                if (_inputBufferNull <= 8)
                    _logger.LogWarning(
                        "[ANDROID-VID] GetInputBuffer({Idx}) 返回 null（共 {N} 次），保留该包待下次重试",
                        idx, _inputBufferNull);
                break;
            }

            // 先 Peek 不 Dequeue：只有确认能安全喂入才出队。
            var pkt = _pendingInput.Peek();
            int capacity = buf.Remaining();

            // 单个压缩包大于输入缓冲是不可恢复的媒体数据错误：截断喂入会让 H.264/H.265 帧损坏、
            // 参考链断裂，整包跳过则会让播放器在丢失关键帧的情况下继续显示 Playing。
            // 出队释放该包并锁存错误，由 DecodeAsync 抛出，经 Core 管线转为 Faulted 与播放器 Error。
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

    /// <summary>把调用方包拷为解码器自有副本（托管数据、无原生所有者）：
    /// 调用方在 DecodeAsync 返回后释放原包，跨调用保留必须独立副本。</summary>
    private static MediaPacket CopyPacket(MediaPacket packet)
        => new(packet.TrackIndex, packet.Data.ToArray(), packet.Timestamp, packet.Duration, packet.KeyFrame);

    /// <summary>排空输出后立即补喂输入。</summary>
    /// <remarks>
    /// MediaCodec 的输入槽位只有在输出缓冲被 <c>ReleaseOutputBuffer</c> 归还后才会腾出，
    /// 而调用链是「收包 -> <see cref="FeedInput"/> -> <see cref="ReadOutput"/>」，即先喂、后排空：
    /// 喂的时候槽位还是满的（必失败），等排空腾出槽位后若不再补喂，只能等下一个包到来才重新尝试。
    /// 且 <see cref="ReadOutput"/> 与 <see cref="DrainOutput"/> 在
    /// <c>_pendingFrames.Count &gt; 0</c> 时直接返回队首、不走 dequeue，于是大部分调用既没排空也没补喂。
    /// 缺这一步会让解码器长期缺少输入，开播期帧率低于目标甚至帧队列耗尽。
    /// </remarks>
    private void FeedAfterDrain()
    {
        _postDrainCalls++;
        int before = _inputQueued;
        FeedInput(0);
        _postDrainFed += _inputQueued - before;
    }
}
