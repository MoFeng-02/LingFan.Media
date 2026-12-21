using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>按时间戳锚定的一路解码音频时间线（只保留声道 0 的样本与每帧起点）。</summary>
internal sealed class DecodedPcm
{
    private readonly List<float> _mono = new();
    private readonly List<Anchor> _anchors = new();

    private readonly record struct Anchor(long StartSample, TimeSpan Timestamp, int SampleRate);

    /// <summary>已解码的音频帧数。</summary>
    public int FrameCount { get; private set; }

    /// <summary>每声道累计样本数。</summary>
    public long TotalSamples { get; private set; }

    /// <summary>首帧采样率（Hz）。</summary>
    public int SampleRate { get; private set; }

    /// <summary>声道数。</summary>
    public int Channels { get; private set; }

    /// <summary>首帧采样格式。</summary>
    public SampleFormat SampleFormat { get; private set; }

    /// <summary>首帧时间戳。</summary>
    public TimeSpan FirstTimestamp { get; private set; }

    /// <summary>末帧时间戳。</summary>
    public TimeSpan LastTimestamp { get; private set; }

    /// <summary>各帧时间戳是否逐帧连续（下一帧起点等于上一帧起点加时长）。</summary>
    public bool TimestampsContiguous { get; private set; } = true;

    /// <summary>首处时间戳不连续的说明（连续时为 null）。</summary>
    public string? FirstDiscontinuity { get; private set; }

    /// <summary>声道 0 的全部样本（[-1, 1]）。</summary>
    public ReadOnlySpan<float> Mono => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_mono);

    /// <summary>追加一帧解码音频（保持解码顺序）。</summary>
    /// <param name="frame">音频帧。</param>
    public void Append(AudioFrame frame)
    {
        if (FrameCount == 0)
        {
            SampleRate = frame.SampleRate;
            Channels = frame.Channels;
            SampleFormat = frame.SampleFormat;
            FirstTimestamp = frame.Timestamp;
        }
        else
        {
            TimeSpan expected = LastTimestamp + _lastDuration;
            TimeSpan diff = frame.Timestamp - expected;
            if (diff.Duration() > TimeSpan.FromMilliseconds(1))
            {
                TimestampsContiguous = false;
                FirstDiscontinuity ??=
                    $"第 {FrameCount} 帧：上一帧 {LastTimestamp} + 时长 {_lastDuration} = {expected}，本帧 {frame.Timestamp}（差 {diff.TotalMilliseconds:F3}ms）";
            }
        }

        float[] interleaved = AudioSamples.ReadInterleaved(frame);
        for (int i = 0; i < frame.FrameCount; i++)
            _mono.Add(interleaved[i * frame.Channels]);

        _anchors.Add(new Anchor(TotalSamples, frame.Timestamp, frame.SampleRate));
        TotalSamples += frame.FrameCount;
        LastTimestamp = frame.Timestamp;
        _lastDuration = frame.Duration;
        FrameCount++;
    }

    private TimeSpan _lastDuration;

    /// <summary>取某样本序号对应的媒体时间（按所属帧的时间戳与采样率换算）。</summary>
    /// <param name="sampleIndex">声道 0 的样本序号。</param>
    /// <returns>该样本的媒体时间。</returns>
    public TimeSpan TimeAtSample(long sampleIndex)
    {
        if (sampleIndex < 0 || sampleIndex >= TotalSamples)
            throw new ArgumentOutOfRangeException(nameof(sampleIndex));

        int lo = 0, hi = _anchors.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (_anchors[mid].StartSample <= sampleIndex) lo = mid;
            else hi = mid - 1;
        }
        Anchor anchor = _anchors[lo];
        long offset = sampleIndex - anchor.StartSample;
        return anchor.Timestamp + TimeSpan.FromTicks((long)(offset * (double)TimeSpan.TicksPerSecond / anchor.SampleRate));
    }
}
