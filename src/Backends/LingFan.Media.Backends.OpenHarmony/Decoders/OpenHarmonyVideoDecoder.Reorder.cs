using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 呈现序重排分部：解码器可能按解码序吐帧（B 帧），按 PTS 升序暂存并释放可确定的前缀，
/// 下游同步管线收到呈现序帧序列（与 Apple 后端同范式）。
/// </summary>
internal sealed partial class OpenHarmonyVideoDecoder
{
    private readonly List<VideoFrame> _reorder = new();
    private TimeSpan _lastReleasedPts = TimeSpan.MinValue;

    // 重排窗口上限：H.264 DPB 最长 16 帧；达到上限强制放出最小 PTS，避免无限攒帧。
    private const int MaxReorderHold = 16;

    // 帧时长缺失时的相邻帧容差（兼容 24/30/60fps 常见帧率）。
    private static readonly TimeSpan ReorderFallbackTolerance = TimeSpan.FromMilliseconds(50);

    /// <summary>把解码帧按 PTS 升序插入重排缓冲，并释放已可确定的前缀。</summary>
    /// <param name="frame">刚解码出的帧（所有权转移给重排缓冲）。</param>
    private void PushFrameOrdered(VideoFrame frame)
    {
        int i = _reorder.Count;
        while (i > 0 && _reorder[i - 1].Timestamp > frame.Timestamp)
            i--;
        _reorder.Insert(i, frame);
        FlushReorder(force: false);
    }

    /// <summary>把重排缓冲中不会再有更小 PTS 插前的帧按序交给待取队列。</summary>
    /// <param name="force">流末强制放出全部剩余帧。</param>
    private void FlushReorder(bool force)
    {
        while (_reorder.Count > 0)
        {
            VideoFrame head = _reorder[0];
            // 队头 PTS 与上一已交付帧相邻（容差内）即可确定不会再有更小 PTS 插前；
            // 否则继续攒，直到窗口上限强制放出（H.264 DPB 最长 16 帧）。
            TimeSpan tolerance = head.Duration > TimeSpan.Zero
                ? head.Duration + head.Duration / 2
                : ReorderFallbackTolerance;
            bool adjacent = _lastReleasedPts == TimeSpan.MinValue
                || (head.Timestamp >= _lastReleasedPts
                    && head.Timestamp - _lastReleasedPts <= tolerance);
            if (!force && !adjacent && _reorder.Count < MaxReorderHold)
                break;

            _reorder.RemoveAt(0);
            _pendingFrames.Enqueue(head);
            _lastReleasedPts = head.Timestamp;
        }
    }

    /// <summary>丢弃重排缓冲全部帧并复位重排状态（定位复位/释放）。</summary>
    private void ClearReorder()
    {
        foreach (var f in _reorder) f.Dispose();
        _reorder.Clear();
        _lastReleasedPts = TimeSpan.MinValue;
    }
}
