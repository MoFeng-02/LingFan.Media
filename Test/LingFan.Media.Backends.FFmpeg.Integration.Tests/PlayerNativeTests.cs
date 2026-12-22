using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Sources;

namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>经公开 <see cref="IMediaPlayer"/> 装配 FFmpeg 后端的整链路原生集成测试（无头渲染 + 静音音频输出）。</summary>
[Collection(NativeMediaCollection.Name)]
public sealed class PlayerNativeTests
{
    private readonly NativeMediaFixture _fixture;

    /// <summary>初始化测试实例。</summary>
    /// <param name="fixture">共享夹具。</param>
    public PlayerNativeTests(NativeMediaFixture fixture) => _fixture = fixture;

    /// <summary>整链路播放用例：覆盖 H.264/AAC MP4、VP9/Opus WebM、MPEG-4/PCM AVI 与 HEVC Main10 MP4。</summary>
    public static TheoryData<string> PlaybackCases => new()
    {
        "avsync_counter_12s_h264_aac.mp4",
        "avsync_counter_12s_vp9_opus.webm",
        "avsync_counter_12s_mpeg4_pcm.avi",
        "avsync_counter_12s_hevc_main10_aac.mp4",
    };

    /// <summary>
    /// Fastest 模式整链路：Open 读出轨道与时长，Play 后交付全部视频帧与约 12 秒音频样本，自然进入 Ended 且无错误事件。
    /// </summary>
    /// <param name="fileName">入库样本文件名。</param>
    /// <returns>测试任务。</returns>
    [Theory]
    [MemberData(nameof(PlaybackCases))]
    public async Task Playback_FastestMode_DeliversEveryFrameAndReachesEnded(string fileName)
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using IMediaPlayer player = _fixture.CreatePlayer();
        player.Mode = ProcessingMode.Fastest;

        int videoFrames = 0;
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
            Interlocked.Exchange(ref lastVideoTicks, ticks);
        };
        player.AudioDataAvailable += frame =>
        {
            Interlocked.Increment(ref audioFrames);
            Interlocked.Add(ref audioSamples, frame.FrameCount);
        };

        await player.OpenAsync(new FileMediaSource(NativeTestEnvironment.AssetPath(fileName)), ct);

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
        videoMonotonic.Should().BeTrue();
        TimeSpan.FromTicks(Interlocked.Read(ref lastVideoTicks)).TotalSeconds.Should().BeApproximately(11.9667, 0.03);

        audioFrames.Should().BeGreaterThan(0);
        double audioSeconds = Interlocked.Read(ref audioSamples) / 48000.0;
        audioSeconds.Should().BeApproximately(12.0, 0.1);
    }

    /// <summary>
    /// 实时播放中段定位到 9 秒：定位后交付的画面时间戳回到目标附近并继续推进到自然结束，无错误事件。
    /// </summary>
    /// <returns>测试任务。</returns>
    [Fact]
    public async Task Seek_DuringRealTimePlayback_ResumesNearTargetAndReachesEnded()
    {
        NativeTestEnvironment.RequireLibraryDirectory();
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using IMediaPlayer player = _fixture.CreatePlayer();

        int errors = 0;
        bool seekRequested = false;
        bool afterSeek = false;
        double maxPtsBeforeSeek = 0;
        double minPtsAfterSeek = double.MaxValue;
        double maxPtsAfterSeek = 0;
        int framesAfterSeek = 0;
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        player.ErrorOccurred += (_, _) => Interlocked.Increment(ref errors);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended)
                ended.TrySetResult();
        };
        player.VideoFrameAvailable += frame =>
        {
            double pts = frame.Timestamp.TotalSeconds;
            // 定位恢复后管线线程可先于调用方置位 afterSeek 交付新时间线帧；定位期间旧时间线帧
            // 可能仍在途（pts 接近 0），不纳入两侧统计。以定位目标前的 8 秒界区分在途帧归属。
            if (Volatile.Read(ref afterSeek)
                || (Volatile.Read(ref seekRequested) && pts >= 8.0))
            {
                Interlocked.Increment(ref framesAfterSeek);
                Interlocked.Exchange(ref minPtsAfterSeek, Math.Min(Volatile.Read(ref minPtsAfterSeek), pts));
                Interlocked.Exchange(ref maxPtsAfterSeek, Math.Max(Volatile.Read(ref maxPtsAfterSeek), pts));
            }
            else if (!Volatile.Read(ref seekRequested))
            {
                Interlocked.Exchange(ref maxPtsBeforeSeek, Math.Max(Volatile.Read(ref maxPtsBeforeSeek), pts));
            }
            firstFrame.TrySetResult();
        };

        await player.OpenAsync(new FileMediaSource(NativeTestEnvironment.AssetPath("avsync_counter_12s_h264_aac.mp4")), ct);
        await player.PlayAsync();

        Task started = await Task.WhenAny(firstFrame.Task, Task.Delay(TimeSpan.FromSeconds(20), ct));
        started.Should().BeSameAs(firstFrame.Task, "实时播放应在 20 秒内交付首帧");

        Volatile.Write(ref seekRequested, true);
        await player.SeekAsync(TimeSpan.FromSeconds(9), ct);
        Volatile.Write(ref afterSeek, true);

        Task completed = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(60), ct));
        completed.Should().BeSameAs(ended.Task, "定位后应在 60 秒内自然结束");
        player.State.Should().Be(MediaState.Ended);
        errors.Should().Be(0);

        Volatile.Read(ref maxPtsBeforeSeek).Should().BeLessThan(9.0, "定位前只应看到定位目标之前的画面");
        framesAfterSeek.Should().BeGreaterThan(0, "定位后必须继续交付画面");
        Volatile.Read(ref maxPtsAfterSeek).Should().BeGreaterThan(11.5, "定位后应继续推进到片尾");
        Volatile.Read(ref minPtsAfterSeek).Should().BeGreaterThan(8.0, "定位后不应回放定位目标之前的旧时间线");
    }
}
