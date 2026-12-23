using Android.Media;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

/// <summary>
/// EOS 排空与待取帧上限分部：待取帧队列的数量/字节上限与记账、FlushAsync 两阶段协议
/// （EOS 入队重试 + 排空直到输出 EOS）与取帧诊断计数。
/// </summary>
internal sealed partial class AndroidVideoDecoder
{
    private readonly Queue<VideoFrame> _pendingFrames = new();
    private long _bufferedFrameBytes;      // 待取帧与重排缓冲中帧的估算字节总量

    // 待取帧上限（数量与估算字节双限）：待取帧与重排缓冲合计不超过该窗口，
    // 输出侧暂不取帧时限制内存占用，并继续让上游有界帧队列代表真实积压。
    // 数量上限大于 MaxReorderHold，保证重排缓冲达到强制释放阈值时能整体移入待取队列。
    private const int MaxPendingFrames = 12;
    private const long MaxPendingFrameBytes = 96L * 1024 * 1024;

    // 取帧诊断计数（Dispose 汇总，定位零产帧各分支分布）
    private long _drainCalls, _drainDequeued, _drainTryAgain;
    private bool _eosQueued;    // EOS 已入队（FlushAsync 重试语义，Reset 清零）
    private bool _eosOutputSeen;// 解码器已回报输出 EOS（DRAIN 真正完成的判据）

    // EOS 排空总超时（秒）兜底：正常 DRAIN 远快于此，仅用于解码器异常时防死锁，
    // 避免 FlushAsync 无限等待把呈现线程挂死。
    private const int DrainTimeoutSeconds = 5;
    // 单次 DrainInto 最多提取的帧数：开播期解码器积压时，无上限的排空会把全部就绪帧
    // 一次性灌进待取队列，使 in-flight 帧数远超帧池每桶容量（16）；超额帧每帧都要
    // 新分配大数组、归还即弃，导致开播期垃圾回收压力集中，进而造成渲染线程停顿。
    /// <summary>单次排空最多提取的帧数上限。
    /// 取 12：低于帧池每桶 16 的上限（GC 风险可控），同时保证排空吞吐。
    /// 上限过小会把帧堵在解码器输出队列里、延缓缓冲归还，DPB 压力下解码器会静默丢弃参考帧。</summary>
    private const int MaxFramesPerDrain = 12;

    /// <summary>Surface 桥接（AHB/GL 路径）常规排空的 dequeue 阻塞超时（us）。
    /// Surface 输出模式下 MediaCodec 的帧渲染与 dequeue 等待强耦合：非阻塞（timeout=0）轮询会令
    /// 解码器持续吞入输入却不渲染输出（画面冻结在首帧后）。10ms 与 FlushAsync 常规排空超时一致：
    /// 30fps 帧距 33ms，等得起。</summary>
    private const long SurfaceDrainWaitUs = 10_000;

    private int BufferedFrameCount => _pendingFrames.Count + _reorder.Count;

    private bool IsFrameBufferFull()
        => BufferedFrameCount >= MaxPendingFrames || _bufferedFrameBytes >= MaxPendingFrameBytes;

    // 按 RGBA 每像素 4 字节估算帧占用，覆盖所有像素格式的内存上界；只用于有界记账，不参与分配。
    private static long EstimateFrameBytes(VideoFrame frame)
        => (long)frame.Width * frame.Height * 4;

    private void TrackFrameBuffered(VideoFrame frame) => _bufferedFrameBytes += EstimateFrameBytes(frame);

    private void EnqueuePendingFrame(VideoFrame frame)
    {
        _pendingFrames.Enqueue(frame);
        TrackFrameBuffered(frame);
    }

    private VideoFrame DequeuePendingFrame()
    {
        var frame = _pendingFrames.Dequeue();
        _bufferedFrameBytes -= EstimateFrameBytes(frame);
        return frame;
    }

    /// <summary>待取帧与重排缓冲已满时，把重排缓冲强制并入待取队列（总量不变）并取走队首一帧腾出容量。</summary>
    private VideoFrame? TryReservePendingFrame()
    {
        if (!IsFrameBufferFull()) return null;
        if (_pendingFrames.Count == 0 && _reorder.Count > 0)
            FlushReorder(force: true);
        return _pendingFrames.Count > 0 ? DequeuePendingFrame() : null;
    }

    /// <inheritdoc/>
    public ValueTask<VideoFrame?> FlushAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureInitialized();
        if (_feedError is not null) throw _feedError;

        // 先排空待喂入队列（含交接槽）
        FeedInput(0);
        TryDrainDeferredInput();

        // 已有解码完成但尚未交出的帧：立即返回，绝不阻塞在 EOS 入队上
        // （否则 EOS 入队重试期间会把已解码帧白白拖住，末段帧被上层 Complete 截断）。
        if (_pendingFrames.Count > 0)
            return new ValueTask<VideoFrame?>(DequeuePendingFrame());

        long deadline = System.Diagnostics.Stopwatch.GetTimestamp()
                        + System.Diagnostics.Stopwatch.Frequency * DrainTimeoutSeconds;

        // 阶段 1：EOS 入队（必须成功）
        // 输入槽满时（喂入被阻）须先排空输出腾出槽位再重试。
        // 必须重试到成功为止（受总 deadline 约束）：EOS 未入队就返回 null 会让上层 DecodeLoop
        // 立刻判定排空完成并 Complete 帧队列，末段 GOP 全部滞留解码器。
        // 排空取到的帧必须立即交还上层，绝不丢弃（丢弃返回值等于每轮白丢一帧）。
        while (!_eosQueued)
        {
            FeedInput(0);
            TryDrainDeferredInput();

            // 【关键】待喂队列（含交接槽）未排空前，绝不能入 EOS。
            // EOS 一旦入队，剩余的包就永远进不了解码器，其帧永久丢失
            // （表现为画面冻结在中段而音频照常播完）。
            if (_pendingInput.Count > 0 || _deferredInput is not null)
            {
                if (DrainOutput(5_000) is { } pending)
                {
                    FeedAfterDrain();
                    return new ValueTask<VideoFrame?>(pending);
                }
                if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                {
                    _logger?.LogWarning(
                        "[ANDROID-VID] EOS 入队受阻：待喂队列仍有 {Pending} 包未入解码器，末段帧将丢失",
                        _pendingInput.Count + (_deferredInput is null ? 0 : 1));
                    break;
                }
                continue;
            }

            int inIdx = _codec!.DequeueInputBuffer(2_000);
            if (inIdx >= 0)
            {
                _codec.QueueInputBuffer(inIdx, 0, 0, 0, (MediaCodecBufferFlags)FlagEndOfStream);
                _eosQueued = true;
                break;
            }
            // 槽仍满：排空输出解锁解码器。取到的帧直接返回上层（下一轮 FlushAsync 再继续入 EOS）。
            if (DrainOutput(5_000) is { } unlocked)
            {
                FeedAfterDrain();
                return new ValueTask<VideoFrame?>(unlocked);
            }

            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
            {
                _logger?.LogWarning(
                    "[ANDROID-VID] EOS 入队超时（{Sec}s，输入槽持续占满），末段重排帧可能丢失",
                    DrainTimeoutSeconds);
                break;
            }
        }

        // 阶段 2：排空输出，直到解码器回报输出 EOS
        // 【关键】单次 DrainOutput 的 TRY_AGAIN **绝不代表排空完成**：EOS 入队后，解码器内部
        // 仍持有末段 GOP 的 B 帧重排缓冲，需多轮 dequeue 才逐步吐出，期间必然穿插 TRY_AGAIN。
        // 持续重试直到 `_eosOutputSeen`（DRAIN 真正的完成判据），总超时兜底防死锁。
        while (true)
        {
            var frame = DrainOutput(_eosQueued && !_eosOutputSeen ? 40_000 : 10_000);
            if (frame is not null)
                return new ValueTask<VideoFrame?>(frame);

            // 未取到帧：仅当已见到输出 EOS 时才算真正排空。
            // 注意：不再因 `!_eosQueued` 提前返回——EOS 未入队时仍应继续把解码器已有输出取干净。
            if (_eosOutputSeen)
                return new ValueTask<VideoFrame?>((VideoFrame?)null);

            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
            {
                _logger?.LogWarning(
                    "[ANDROID-VID] EOS 排空超时（{Sec}s，未见输出 EOS），末段重排帧可能丢失",
                    DrainTimeoutSeconds);
                return new ValueTask<VideoFrame?>((VideoFrame?)null);
            }
            // 未见 EOS：解码器仍在重排，继续等下一轮。
        }
    }
}
