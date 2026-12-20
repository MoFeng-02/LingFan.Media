using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>FFmpeg 音频解码器的原生集成测试：真实码流解码后的采样率、声道、采样格式、总样本数与时间戳连续性。</summary>
[Collection(NativeMediaCollection.Name)]
public sealed class AudioDecodeNativeTests
{
    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public AudioDecodeNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>音频解码用例参数。</summary>
    /// <param name="File">入库样本文件名。</param>
    /// <param name="SampleRate">期望采样率（Hz）。</param>
    /// <param name="SampleFormat">期望的输出采样格式。</param>
    public sealed record Case(string File, int SampleRate, SampleFormat SampleFormat);

    /// <summary>覆盖 AAC/Opus/PCM/MP3 四种音频解码路径。</summary>
    public static TheoryData<Case> Cases => new()
    {
        new Case("avsync_counter_12s_h264_aac.mp4", 48000, SampleFormat.F32),
        new Case("avsync_counter_12s_vp9_opus.webm", 48000, SampleFormat.F32),
        new Case("avsync_counter_12s_mpeg4_pcm.avi", 48000, SampleFormat.S16),
        new Case("avsync_counter_12s_mpeg4_mp3.avi", 44100, SampleFormat.F32),
    };

    /// <summary>整条音频轨逐帧解码：格式、声道、约 12 秒的总样本量与时间戳连续性符合样本声明。</summary>
    /// <param name="c">用例参数。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task DecodeAudio_ProducesFullDurationWithExpectedFormatAndTimestamps(Case c)
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        var pcm = new DecodedPcm();
        await NativeDecode.DecodeAudioAsync(_fixture, c.File, pcm.Append, TestContext.Current.CancellationToken);

        pcm.FrameCount.Should().BeGreaterThan(0);
        pcm.SampleRate.Should().Be(c.SampleRate);
        pcm.Channels.Should().Be(2);
        pcm.SampleFormat.Should().Be(c.SampleFormat);
        // AAC 编码延迟使首帧 PTS 为负（约 -21ms 的 priming）；Opus/PCM 从 0 起。
        pcm.FirstTimestamp.Should().BeLessThanOrEqualTo(TimeSpan.Zero);
        pcm.FirstTimestamp.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(-25));
        pcm.TimestampsContiguous.Should().BeTrue(pcm.FirstDiscontinuity ?? "音频帧时间戳应首尾相接");

        double seconds = pcm.TotalSamples / (double)c.SampleRate;
        seconds.Should().BeApproximately(12.0, 0.1);

        // 解码结果不能是静音：整段 RMS 必须显著大于零。
        ReadOnlySpan<float> mono = pcm.Mono;
        double sum = 0;
        for (int i = 0; i < mono.Length; i++)
            sum += (double)mono[i] * mono[i];
        Math.Sqrt(sum / mono.Length).Should().BeGreaterThan(0.01);
    }
}
