namespace LingFan.Media.Formats.MP4.Demuxer;

/// <summary>
/// MP4Demuxer 的定位分部：按 stss 同步采样表定位到目标呈现时间之前最近的关键帧。
/// </summary>
internal sealed partial class MP4Demuxer
{
    /// <inheritdoc/>
    /// <remarks>
    /// 落点语义遵循契约：返回 true 只表示请求被接受，实际落在目标前最近同步采样，
    /// 精确落点由消费方读回位置或丢弃目标前帧达成。未打开/已关闭返回 false；已释放抛
    /// <see cref="ObjectDisposedException"/>。
    /// </remarks>
    public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        if (!_opened || _stream == null) return Task.FromResult(false);

        long targetTicks = position.Ticks;
        for (int i = 0; i < _videoTracks.Count; i++)
        {
            var track = _videoTracks[i];
            // 目标呈现时间扣除 elst 平移后换回媒体时间单位，再查同步采样
            double unitsPerTick = (double)track.Timescale / TimeSpan.TicksPerSecond;
            long targetUnits = (long)((targetTicks - track.PtsOffsetTicks) * unitsPerTick);
            _cursors[i] = track.Samples.FindSeekTarget(targetUnits);
        }
        return Task.FromResult(true);
    }
}