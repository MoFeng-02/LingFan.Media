using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 倍速回退契约：含音频会话没有可用时间拉伸时，整个会话保持原速，
/// 不能让公开速率已生效而视频独自按非 1 倍主钟播放。
/// </summary>
public sealed class PlaybackRateFallbackTests
{
    private static MediaPlayer CreatePlayer(bool withAudioOutput, bool hasAudioTrack = true)
    {
        return new MediaPlayer(
            new StubStreamFactory(),
            new StubDemuxerFactory(hasAudioTrack),
            new StubVideoDecoderFactory(),
            null,
            null,
            null,
            withAudioOutput ? new StubAudioOutputFactory() : null,
            NullLoggerFactory.Instance,
            NullLogger<MediaPlayer>.Instance);
    }

    /// <summary>打开含音频会话后，无拉伸能力的非 1x 请求不得改变主钟速度。</summary>
    [Fact]
    public async Task PlaybackRate_OpenAudioWithoutStretch_AppliesUnityToClock()
    {
        using var player = CreatePlayer(withAudioOutput: true);
        await player.OpenAsync(new StubSource(), TestContext.Current.CancellationToken);
        var clock = new MediaClock();
        player.SetClockForTests(clock);

        player.PlaybackRate = 2f;

        player.PlaybackRate.Should().Be(2f);
        clock.Speed.Should().Be(1f, "音频不能拉伸时主钟必须与原速音频一致");
    }

    /// <summary>纯视频装配不受音频拉伸缺失影响，仍按请求速率驱动主钟。</summary>
    [Fact]
    public async Task PlaybackRate_VideoOnlySession_AppliesRequestedRate()
    {
        using var player = CreatePlayer(withAudioOutput: true, hasAudioTrack: false);
        await player.OpenAsync(new StubSource(), TestContext.Current.CancellationToken);
        var clock = new MediaClock();
        player.SetClockForTests(clock);

        player.PlaybackRate = 2f;

        clock.Speed.Should().Be(2f);
    }

    /// <summary>容器含音频轨但未注册音频输出时，同样按含音频会话回退原速并保持一致告警条件。</summary>
    [Fact]
    public async Task PlaybackRate_AudioTrackWithoutAudioOutput_AppliesUnityToClock()
    {
        using var player = CreatePlayer(withAudioOutput: false, hasAudioTrack: true);
        await player.OpenAsync(new StubSource(), TestContext.Current.CancellationToken);
        var clock = new MediaClock();
        player.SetClockForTests(clock);

        player.PlaybackRate = 2f;

        clock.Speed.Should().Be(1f);
    }

    private sealed class StubSource : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.File;
        public string Identifier => "test.mp4";
    }

    private sealed class StubStream : IMediaStream
    {
        public int Read(Span<byte> buffer) => 0;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => ValueTask.FromResult(0);
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public long Length => 0;
        public long Position => 0;
        public bool CanSeek => false;
        public string? Location => null;
        public long Seek(long offset, SeekOrigin origin) => offset;
        public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;
        public void Close() { }
    }

    private sealed class StubStreamFactory : IMediaStreamFactory
    {
        public IMediaStream Create(IMediaSource source) => new StubStream();
        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromResult<IMediaStream>(new StubStream());
    }

    private sealed class StubDemuxer(bool hasAudio) : IMediaDemuxer
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [hasAudio
            ? new MediaTrack { Index = 0, Type = TrackType.Audio, AudioCodec = AudioCodec.AAC, IsDefault = true }
            : new MediaTrack { Index = 0, Type = TrackType.Video, VideoCodec = VideoCodec.H264, IsDefault = true }];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(1) };
        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default) => ValueTask.FromResult<MediaPacket?>(null);
        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubDemuxerFactory(bool hasAudio) : IMediaDemuxerFactory
    {
        public IMediaDemuxer Create(IMediaStream stream) => new StubDemuxer(hasAudio);
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult<IMediaDemuxer>(new StubDemuxer(hasAudio));
    }

    private sealed class StubVideoDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => Substitute.For<IVideoDecoder>();
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult(Substitute.For<IVideoDecoder>());
    }

    private sealed class StubAudioOutputFactory : IAudioOutputFactory
    {
        public IAudioOutput Create() => new StubAudioOutput();
    }

    private sealed class StubAudioOutput : IAudioOutput
    {
        public float Volume { get; set; } = 1f;
        public TimeSpan Latency => TimeSpan.Zero;
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(int sampleRate, int channels) { }
        public void Submit(AudioFrame frame) { }
        public void Pause() { }
        public void Resume() { }
        public void Flush() { }
        public TimeSpan GetPlaybackPosition() => TimeSpan.Zero;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>超出支持范围的自定义速率显式拒绝，不进入 atempo 串联分解。</summary>
    [Theory]
    [InlineData(0.1f)]
    [InlineData(100f)]
    public void PlaybackRate_OutsideSupportedRange_Throws(float value)
    {
        using var player = CreatePlayer(withAudioOutput: false);

        Action act = () => player.PlaybackRate = value;

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
