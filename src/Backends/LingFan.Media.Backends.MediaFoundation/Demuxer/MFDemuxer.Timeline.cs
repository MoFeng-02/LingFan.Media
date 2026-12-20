namespace LingFan.Media.Backends.MediaFoundation.Demuxer;

// MFDemuxer 的时间戳归一化职责段（部分类）：MF SourceReader 对 MP4 按「首 DTS 归零」处理各流，
// 含 B 帧的视频流会被整体平移一个重排延迟（首帧 PTS 不再是 0，而音频从 0 起），
// 造成视频相对音频滞后若干帧。本段按帧时长识别该平移并在提取时校正。
internal sealed partial class MFDemuxer
{
    // 视频/音频流索引与帧时长（ParseTracks 时记录，用于时间戳归一化判定）。
    private int _videoStreamIndex = -1;
    private int _audioStreamIndex = -1;
    private long _videoFrameDurationTicks;

    // 首样本原始时间戳（100ns）与校正结果；偏移一经判定不再变化（同一流全程同一平移量）。
    private long _firstVideoTimestampTicks = -1;
    private long _firstAudioTimestampTicks = -1;
    private long _videoTimestampOffsetTicks;
    private bool _videoOffsetResolved;

    // 预读顺序：先非视频流（音频）后视频流，使视频首样本提取时已拿到音频首时间戳。
    private int[] _lookaheadOrder = Array.Empty<int>();

    /// <summary>
    /// 提取样本时校正视频时间戳，并在首个视频/音频样本时间戳都已知后判定一次偏移。
    /// </summary>
    /// <param name="streamIndex">MF 流索引。</param>
    /// <param name="timestamp">ReadSample 给出的原始时间戳（100ns）。</param>
    /// <returns>校正后的时间戳（非视频流原样返回）。</returns>
    private long AdjustVideoTimestamp(int streamIndex, long timestamp)
    {
        if (streamIndex == _videoStreamIndex)
        {
            if (_firstVideoTimestampTicks < 0)
            {
                _firstVideoTimestampTicks = timestamp;
                ResolveVideoTimestampOffset();
            }
            return timestamp - _videoTimestampOffsetTicks;
        }

        if (streamIndex == _audioStreamIndex && _firstAudioTimestampTicks < 0)
        {
            _firstAudioTimestampTicks = timestamp;
            ResolveVideoTimestampOffset();
        }
        return timestamp;
    }

    /// <summary>
    /// 判定 MF 是否对视频时间线做了「首 DTS 归零」平移：首个视频样本时间戳晚于首个音频样本、
    /// 且差值恰为帧时长的整数倍时视为 B 帧重排延迟，视频时间戳整体减去该差值。
    /// 音频 priming 与视频帧时长不成整倍（如 1024 采样@48kHz 对 30fps），TS 等整体平移容器的两流起点也不成整倍，
    /// 这两种情况不校正。
    /// </summary>
    private void ResolveVideoTimestampOffset()
    {
        if (_videoOffsetResolved || _firstVideoTimestampTicks < 0 || _firstAudioTimestampTicks < 0)
            return;
        _videoOffsetResolved = true;

        if (_videoFrameDurationTicks <= 0)
            return;

        long diff = _firstVideoTimestampTicks - _firstAudioTimestampTicks;
        if (diff <= 0)
            return;

        long frames = (long)Math.Round((double)diff / _videoFrameDurationTicks);
        if (frames < 1)
            return;

        // 容差取帧时长四分之一与 2ms 的较大者（时间戳取整误差远小于此）。
        long tolerance = Math.Max(_videoFrameDurationTicks / 4, TimeSpan.TicksPerMillisecond * 2);
        if (Math.Abs(diff - frames * _videoFrameDurationTicks) > tolerance)
            return;

        _videoTimestampOffsetTicks = diff;
        _logger.LogInformation(
            "MF 视频时间戳校正：首帧视频 {Video} 晚于首帧音频 {Audio} 共 {Frames} 帧（帧时长 {Frame}），视频时间戳整体减去该偏移",
            TimeSpan.FromTicks(_firstVideoTimestampTicks), TimeSpan.FromTicks(_firstAudioTimestampTicks),
            frames, TimeSpan.FromTicks(_videoFrameDurationTicks));
    }
}
