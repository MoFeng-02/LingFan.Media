using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.Apple.Decoders;

// AppleVideoDecoder 的呈现序重排职责段（部分类，按职责拆分，编译期等价）。
// VideoToolbox 按解码序回调，含 B 帧时帧 PTS 非单调；这里按 PTS 升序暂存并释放可确定的前缀，
// 让下游同步管线收到的是呈现序帧序列。
internal sealed partial class AppleVideoDecoder
{
    private readonly List<VideoFrame> _reorder = new();
    private TimeSpan _lastReleasedPts = TimeSpan.MinValue;
    private TimeSpan _lastReleasedDuration;

    // 帧时长缺失时的相邻帧容差；有帧时长时取 1.5 倍时长，兼容 24/30/60fps 等常见帧率。
    private static readonly TimeSpan ReorderFallbackTolerance = TimeSpan.FromMilliseconds(50);

    // 重排窗口上限：H.264 DPB 最长 16 帧；缓冲达到上限时强制放出最小 PTS，避免无限攒帧。
    private const int MaxReorderHold = 16;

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

    /// <summary>把重排缓冲中已确定不会再有更小 PTS 插到前面的帧按序交给待取队列。</summary>
    /// <param name="force">流末强制放出全部剩余帧。</param>
    private void FlushReorder(bool force)
    {
        while (_reorder.Count > 0)
        {
            VideoFrame head = _reorder[0];
            TimeSpan ahead = _lastReleasedPts == TimeSpan.MinValue
                ? TimeSpan.MaxValue
                : head.Timestamp - _lastReleasedPts;
            TimeSpan tolerance = _lastReleasedDuration > TimeSpan.Zero
                ? _lastReleasedDuration + _lastReleasedDuration / 2
                : ReorderFallbackTolerance;
            bool adjacent = _lastReleasedPts == TimeSpan.MinValue
                || (ahead >= TimeSpan.Zero && ahead <= tolerance);
            if (!force && !adjacent && _reorder.Count < MaxReorderHold)
                break;

            _reorder.RemoveAt(0);
            _pendingFrames.Enqueue(head);
            _lastReleasedPts = head.Timestamp;
            _lastReleasedDuration = head.Duration;
        }
    }

    /// <summary>丢弃重排缓冲中的全部帧并复位重排状态（定位复位 / 释放）。</summary>
    private void ClearReorder()
    {
        for (int i = 0; i < _reorder.Count; i++)
            _reorder[i].Dispose();
        _reorder.Clear();
        _lastReleasedPts = TimeSpan.MinValue;
        _lastReleasedDuration = TimeSpan.Zero;
    }
}
