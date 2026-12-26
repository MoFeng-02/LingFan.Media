using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback;

/// <summary>回退播放器对外倍速 setter 的取值范围契约测试。</summary>
public sealed class FallbackPlaybackRateTests
{
    /// <summary>超出支持范围的速率在写入本地偏好前即被拒绝。</summary>
    [Theory]
    [InlineData(0.1f)]
    [InlineData(100f)]
    [InlineData(float.NaN)]
    public void PlaybackRate_OutsideSupportedRange_ThrowsWithoutChangingValue(float value)
    {
        var player = CreatePlayer();
        try
        {
            player.PlaybackRate = 1.25f;

            Action act = () => player.PlaybackRate = value;

            act.Should().Throw<ArgumentOutOfRangeException>();
            player.PlaybackRate.Should().Be(1.25f);
        }
        finally
        {
            player.Dispose();
        }
    }

    private static FallbackMediaPlayer CreatePlayer()
    {
        var composer = new FakeComposerFactory
        {
            Selector = demuxer => new FakeMediaPlayer(BackendGrouping.NameOf(demuxer)),
        };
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
