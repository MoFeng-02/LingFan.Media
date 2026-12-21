using System.Runtime.InteropServices;
using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>
/// FFmpeg 音频解码器 Reset 的重采样延迟线回归：定位后首批输出不得残留定位前的采样。
/// </summary>
/// <remarks>
/// 样本蜂鸣在整秒起 100ms。输出率设为与源不同使重采样生效（SwrContext 延迟线非空）：
/// 在蜂鸣进行中定位到静音区并 Reset，若延迟线未清空，首批输出会泄漏蜂鸣采样。
/// </remarks>
[Collection(NativeMediaCollection.Name)]
public sealed class AudioResetNativeTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    // 静音判定阈值：远高于 AAC 编解码噪声（<0.005），远低于蜂鸣幅值（>0.1）。
    private const float SilenceThreshold = 0.02f;

    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public AudioResetNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Reset_AfterSeekIntoSilence_DoesNotLeakResamplerDelayLine()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        var ct = TestContext.Current.CancellationToken;

        await using DemuxSession session = await DemuxSession.OpenAsync(_fixture, SampleFile, ct);
        MediaTrack track = session.Demuxer.Tracks.Single(t => t.Type == TrackType.Audio);
        AudioTrackInfo info = track.AudioInfo ?? throw new InvalidOperationException("音频轨道缺少 AudioInfo。");
        int trackIndex = track.Index;

        // 输出率与源（48kHz）不同 → 重采样生效，SwrContext 延迟线非空。
        using IAudioDecoder decoder = _fixture.AudioDecoderFactory.Create(track.AudioCodec!.Value, new AudioSettings
        {
            CodecConfiguration = info.CodecConfiguration,
            TimeBase = info.TimeBase,
            SourceSampleRate = info.SampleRate > 0 ? info.SampleRate : null,
            SourceChannels = info.Channels > 0 ? info.Channels : null,
            OutputSampleRate = 44100,
        });

        // 1) 解码到蜂鸣进行中（2.0s 起 100ms 蜂鸣）：延迟线充入响亮采样。
        float preSeekPeak = 0f;
        while (await session.Demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != trackIndex) continue;
                if (packet.Timestamp >= TimeSpan.FromSeconds(2.05)) break;
                if (await decoder.DecodeAsync(packet) is { } frame)
                {
                    try { preSeekPeak = Math.Max(preSeekPeak, PeakAmplitude(frame)); }
                    finally { frame.Dispose(); }
                }
            }
            finally { packet.Dispose(); }
        }
        preSeekPeak.Should().BeGreaterThan(0.1f, "定位前必须已解出蜂鸣，否则延迟线未被充入、测试空转");

        // 2) 定位到静音区（2.5s）并 Reset。
        (await session.Demuxer.SeekAsync(TimeSpan.FromSeconds(2.5), ct)).Should().BeTrue();
        decoder.Reset();

        // 3) 定位后的首批输出（约 2000 采样）必须全部静音：延迟线泄漏会在首批样本出现蜂鸣幅值。
        // 解封装定位落在目标前的关键帧，与播放器管线同口径：跳过目标前的包再喂解码器。
        var seekTarget = TimeSpan.FromSeconds(2.5);
        int collected = 0;
        float postSeekPeak = 0f;
        while (await session.Demuxer.ReadPacketAsync(ct) is { } packet)
        {
            try
            {
                if (packet.TrackIndex != trackIndex) continue;
                if (packet.Timestamp < seekTarget) continue;
                if (await decoder.DecodeAsync(packet) is { } frame)
                {
                    try
                    {
                        postSeekPeak = Math.Max(postSeekPeak, PeakAmplitude(frame));
                        collected += frame.FrameCount;
                    }
                    finally { frame.Dispose(); }
                }
            }
            finally { packet.Dispose(); }
            if (collected >= 2000) break;
        }

        collected.Should().BeGreaterThanOrEqualTo(2000, "定位后应能继续解出音频");
        postSeekPeak.Should().BeLessThan(SilenceThreshold,
            "定位到静音区后首批输出残留了定位前的蜂鸣采样（重采样延迟线未随 Reset 清空）");
    }

    /// <summary>帧内最大绝对幅值（F32 交错）。</summary>
    private static float PeakAmplitude(AudioFrame frame)
    {
        frame.SampleFormat.Should().Be(SampleFormat.F32);
        ReadOnlySpan<float> samples = MemoryMarshal.Cast<byte, float>(frame.Data.Span);
        float peak = 0f;
        for (int i = 0; i < samples.Length; i++)
            peak = Math.Max(peak, Math.Abs(samples[i]));
        return peak;
    }
}
