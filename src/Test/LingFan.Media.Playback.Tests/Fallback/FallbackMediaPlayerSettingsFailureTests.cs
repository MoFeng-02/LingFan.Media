using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback;

/// <summary>
/// 回退包装播放器在后端已打开成功、但本地设置回灌失败时的活动位一致性：
/// 已释放的候选不得遗留在 <c>_active</c>，公开属性与操作必须表现为「尚未打开」。
/// </summary>
public sealed class FallbackMediaPlayerSettingsFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 两个后端的设置回灌均失败：候选逐个被释放，活动位为空；后续播放按未打开拒绝，音量设置不再触碰已释放后端。
    /// </summary>
    [Fact]
    public async Task OpenAsync_SettingsApplyFails_DoesNotLeaveDisposedBackendActive()
    {
        var provider = new FakeServiceProvider();
        provider.AddFactories<IMediaDemuxerFactory>(new AlphaDemuxerFactory(), new BetaDemuxerFactory());
        provider.AddFactories<IVideoDecoderFactory>(new VideoFakes.AlphaDecoderFactory());
        provider.AddFactories<IAudioDecoderFactory>(new AudioFakes.AlphaDecoderFactory());
        provider.AddFactories<ISubtitleDecoderFactory>();
        var composer = new FakeComposerFactory
        {
            Selector = demuxer => new FakeMediaPlayer(BackendGrouping.NameOf(demuxer))
            {
                ApplySettingsException = new InvalidOperationException("回灌设置失败"),
            },
        };
        provider.AddKeyed(typeof(IMediaPlayerFactory), "composer", composer);
        var factory = new BackendFallbackMediaPlayerFactory(
            provider, loggerFactory: null, new FakeStreamFactory(), new FakeFormatDetector(), preferredBackend: null);

        await using var player = (FallbackMediaPlayer)factory.Create();
        var act = () => player.OpenAsync(new TestMediaSource("a.mp4"), Ct);

        await act.Should().ThrowAsync<MediaBackendUnsupportedException>();
        composer.Created.Should().HaveCount(2);
        composer.Created.Should().OnlyContain(p => p.IsDisposed, "设置回灌失败的候选必须被释放");
        player.State.Should().Be(MediaState.Error);

        var play = () => player.PlayAsync();
        await play.Should().ThrowAsync<InvalidOperationException>("活动位不得残留已释放后端");
        var volume = () => player.Volume = 0.5f;
        volume.Should().NotThrow("已释放的后端不再接收音量设置");
        player.Volume.Should().Be(0.5f);
    }
}