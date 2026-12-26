using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback;

/// <summary>回退播放器跨会话事件丢弃与多类事件订阅者异常隔离测试。</summary>
public sealed class FallbackMediaPlayerEventTests
{
    /// <summary>位置、错误与字幕事件的异常订阅者也不得阻断后续订阅者。</summary>
    [Fact]
    public async Task Events_AllForwardedTypes_IsolateThrowingSubscribers()
    {
        var composer = new FakeComposerFactory();
        await using var player = CreatePlayer(composer);
        var positionSeen = false;
        var errorSeen = false;
        var subtitleSeen = false;
        player.PositionChanged += (_, _) => throw new InvalidOperationException("位置订阅者故障");
        player.PositionChanged += (_, _) => positionSeen = true;
        player.ErrorOccurred += (_, _) => throw new InvalidOperationException("错误订阅者故障");
        player.ErrorOccurred += (_, _) => errorSeen = true;
        player.SubtitleReceived += (_, _) => throw new InvalidOperationException("字幕订阅者故障");
        player.SubtitleReceived += (_, _) => subtitleSeen = true;
        await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

        composer.Created[0].RaisePositionChanged(TimeSpan.FromSeconds(1));
        composer.Created[0].RaiseError(new MediaErrorEventArgs(
            MediaErrorCode.SourceOpenFailed, "测试错误", new InvalidOperationException(), false));
        composer.Created[0].RaiseSubtitle(new SubtitleFrame("hi", TimeSpan.Zero, TimeSpan.FromSeconds(1)));

        positionSeen.Should().BeTrue();
        errorSeen.Should().BeTrue();
        subtitleSeen.Should().BeTrue();
    }

    /// <summary>换源后旧会话的帧事件不能转发到新会话的订阅者。</summary>
    [Fact]
    public async Task Events_AfterReopen_DropsOldAudioAndVideoFrames()
    {
        var composer = new FakeComposerFactory();
        var audioCount = 0;
        var videoCount = 0;
        await using var player = CreatePlayer(composer);
        player.AudioDataAvailable += _ => audioCount++;
        player.VideoFrameAvailable += _ => videoCount++;
        await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
        var first = composer.Created[0];
        await player.OpenAsync(new TestMediaSource("b.mp4"), TestContext.Current.CancellationToken);
        var second = composer.Created[^1];
        using var audio = new AudioFrame(new byte[2], 48000, 1, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(1), 1);
        using var videoResource = new SoftwareFrameResource(1, 1, PixelFormat.RGBA32, 4);
        using var video = new VideoFrame(1, 1, PixelFormat.RGBA32, videoResource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(1), true);

        first.RaiseAudioFrame(audio);
        first.RaiseVideoFrame(video);
        second.RaiseAudioFrame(audio);
        second.RaiseVideoFrame(video);

        audioCount.Should().Be(1);
        videoCount.Should().Be(1);
    }

    private static FallbackMediaPlayer CreatePlayer(FakeComposerFactory composer)
    {
        composer.Selector = demuxer => new FakeMediaPlayer(BackendGrouping.NameOf(demuxer));
        var provider = new FakeServiceProvider();
        provider.AddFactories<IMediaDemuxerFactory>(new AlphaDemuxerFactory(), new BetaDemuxerFactory());
        provider.AddFactories<IVideoDecoderFactory>(new VideoFakes.AlphaDecoderFactory());
        provider.AddFactories<IAudioDecoderFactory>(new AudioFakes.AlphaDecoderFactory());
        provider.AddFactories<ISubtitleDecoderFactory>();
        provider.AddKeyed(typeof(IMediaPlayerFactory), "composer", composer);
        var factory = new BackendFallbackMediaPlayerFactory(
            provider, loggerFactory: null, new FakeStreamFactory(), new FakeFormatDetector(), preferredBackend: null);
        return (FallbackMediaPlayer)factory.Create();
    }
}
