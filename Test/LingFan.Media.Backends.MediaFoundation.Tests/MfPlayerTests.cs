using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>经公开 <see cref="IMediaPlayer"/> 装配 MediaFoundation 后端软件路径的整链路原生集成测试。</summary>
[Collection(MfCollection.Name)]
public sealed class MfPlayerTests
{
    private const string SampleFile = "avsync_counter_12s_h264_aac.mp4";

    private readonly MfFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public MfPlayerTests(MfFixture fixture) => _fixture = fixture;

    /// <summary>
    /// Fastest 模式整链路：Open 读出轨道与时长，Play 后交付全部 360 个视频帧与约 12 秒音频样本，
    /// 自然进入 Ended 且无错误事件、无丢帧。
    /// </summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task Playback_FastestMode_SoftwarePath_DeliversEveryFrameAndReachesEnded()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using IMediaPlayer player = _fixture.CreatePlayer();
        player.Mode = ProcessingMode.Fastest;

        int videoFrames = 0;
        long firstVideoTicks = 0;
        long lastVideoTicks = 0;
        bool videoMonotonic = true;
        long audioFrames = 0;
        long audioSamples = 0;
        int errors = 0;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        player.ErrorOccurred += (_, _) => Interlocked.Increment(ref errors);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended)
                ended.TrySetResult();
        };
        player.VideoFrameAvailable += frame =>
        {
            long ticks = frame.Timestamp.Ticks;
            long previous = Interlocked.Read(ref lastVideoTicks);
            if (Interlocked.Increment(ref videoFrames) > 1 && ticks <= previous)
                videoMonotonic = false;
            if (videoFrames == 1)
                Interlocked.Exchange(ref firstVideoTicks, ticks);
            Interlocked.Exchange(ref lastVideoTicks, ticks);
        };
        player.AudioDataAvailable += frame =>
        {
            Interlocked.Increment(ref audioFrames);
            Interlocked.Add(ref audioSamples, frame.FrameCount);
        };

        await player.OpenAsync(new FileMediaSource(MfTestEnvironment.AssetPath(SampleFile)), ct);
        player.Duration.TotalSeconds.Should().BeApproximately(12.0, 0.25);
        player.Session.Should().NotBeNull();
        player.Session!.VideoTracks.Should().HaveCount(1);
        player.Session.AudioTracks.Should().HaveCount(1);

        await player.PlayAsync();
        Task completed = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(60), ct));
        completed.Should().BeSameAs(ended.Task, "Fastest 模式播放 12 秒样本应在 60 秒内自然结束");

        player.State.Should().Be(MediaState.Ended);
        errors.Should().Be(0);
        player.VideoDroppedFrames.Should().Be(0);

        videoFrames.Should().Be(360);
        videoMonotonic.Should().BeTrue("视频帧时间戳应严格递增");
        // 视频时间线与容器 PTS 一致（首帧约 0s、末帧约 11.9667s），不含 B 帧重排延迟平移。
        TimeSpan.FromTicks(Interlocked.Read(ref firstVideoTicks)).TotalSeconds.Should().BeApproximately(0.0, 0.02);
        TimeSpan.FromTicks(Interlocked.Read(ref lastVideoTicks)).TotalSeconds.Should().BeApproximately(11.9667, 0.03);

        audioFrames.Should().BeGreaterThan(0);
        (Interlocked.Read(ref audioSamples) / 48000.0).Should().BeApproximately(12.0, 0.15);
    }
}
