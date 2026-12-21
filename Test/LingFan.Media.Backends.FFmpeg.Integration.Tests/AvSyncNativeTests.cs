using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>
/// 音画同步的原生集成测试：从解码后的画面内容（整秒黄色横条）与解码后的 PCM（整秒蜂鸣起点）各自求时间线，
/// 断言两者都与样本设计的整秒边界一致，且彼此偏差在容差内。
/// </summary>
[Collection(NativeMediaCollection.Name)]
public sealed class AvSyncNativeTests
{
    private const int ExpectedBeeps = 12;

    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public AvSyncNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>音画同步用例：覆盖 H.264/AAC、VP9/Opus 与零偏移基准 MPEG-4/PCM 三种解码路径。</summary>
    public static TheoryData<string> Cases => new()
    {
        "avsync_counter_12s_h264_aac.mp4",
        "avsync_counter_12s_vp9_opus.webm",
        "avsync_counter_12s_mpeg4_pcm.avi",
    };

    /// <summary>
    /// 每秒整点：画面顶部横条由背景色翻为黄色，同时解码音频出现蜂鸣上升沿；两者时间差不超过 30ms。
    /// </summary>
    /// <param name="fileName">入库样本文件名。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task DecodedVideoSecondBoundaries_AlignWithDecodedAudioBeepOnsets(string fileName)
    {
        NativeTestEnvironment.RequireLibraryDirectory();

        // 视频侧：整秒首帧顶部横条翻为黄色，取每次翻色的首帧 PTS 作为画面秒边界。
        var yellowOnsets = new List<TimeSpan>();
        bool previousYellow = false;
        await NativeDecode.DecodeVideoAsync(_fixture, fileName, frame =>
        {
            bool yellow = VideoTopBar.IsYellow(frame);
            if (yellow && !previousYellow)
                yellowOnsets.Add(frame.Timestamp);
            previousYellow = yellow;
        }, TestContext.Current.CancellationToken);

        // 音频侧：整秒前 80ms 的 1kHz 蜂鸣，取每次越过能量阈值的窗口起点作为声音秒边界。
        var pcm = new DecodedPcm();
        await NativeDecode.DecodeAudioAsync(_fixture, fileName, pcm.Append, TestContext.Current.CancellationToken);
        List<long> onsetSamples = AudioSamples.FindOnsetSampleIndices(pcm.Mono, pcm.SampleRate);
        List<TimeSpan> audioOnsets = onsetSamples.Select(pcm.TimeAtSample).ToList();

        yellowOnsets.Should().HaveCount(ExpectedBeeps, "每秒一次黄色横条，共 12 个整秒");
        audioOnsets.Should().HaveCount(ExpectedBeeps, "每秒一次蜂鸣，共 12 个整秒");

        for (int second = 0; second < ExpectedBeeps; second++)
        {
            yellowOnsets[second].TotalSeconds.Should().BeApproximately(second, 0.03, $"第 {second} 秒的画面边界");
            audioOnsets[second].TotalSeconds.Should().BeApproximately(second, 0.03, $"第 {second} 秒的蜂鸣起点");
            double offsetMs = (audioOnsets[second] - yellowOnsets[second]).TotalMilliseconds;
            Math.Abs(offsetMs).Should().BeLessThanOrEqualTo(30, $"第 {second} 秒的音画偏差应在 30ms 内");
        }
    }
}
