using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 含视频轨但未注册视频渲染器：视频管线按既定单路边界不装配（无头消费须显式注册 NoOp 渲染器），
/// 但打开时必须记录警告，避免调用方静默拿到零帧。
/// </summary>
public sealed class MediaPlayerVideoTrackWithoutRendererTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 仅注册解码后端、不注册渲染器工厂打开视频媒体：Open 成功但记录未装配视频管线的警告。
    /// 失败证明无渲染器的视频媒体静默缺席、调用方无从得知视频帧不会到达。
    /// </summary>
    [Fact]
    public async Task OpenAsync_VideoTrackWithoutRenderer_LogsWarning()
    {
        var logger = new RecordingLogger();
        var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(),
            new StubVideoDecoderFactory(), audioDecoderFactory: null, subtitleDecoderFactory: null,
            videoRendererFactory: null, audioOutputFactory: null,
            NullLoggerFactory.Instance, logger);

        await using var _dispose = player;
        await player.OpenAsync(new StubSource(), Ct);

        player.State.Should().Be(MediaState.Idle);
        logger.Warnings.Should().ContainSingle(w => w.Contains("未注册视频渲染器"));
    }

    private sealed class RecordingLogger : ILogger<MediaPlayer>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    private sealed class StubSource : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.File;
        public string Identifier => "video-without-renderer.mp4";
    }

    private sealed class StubStreamFactory : IMediaStreamFactory
    {
        public IMediaStream Create(IMediaSource source) => new StubStream();
        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromResult<IMediaStream>(new StubStream());
    }

    private sealed class StubStream : IMediaStream
    {
        public int Read(Span<byte> buffer) => 0;
        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => ValueTask.FromResult(0);
        public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
        public long Length => 0;
        public long Position => 0;
        public bool CanSeek => true;
        public string? Location => null;
        public long Seek(long offset, SeekOrigin origin) => offset;
        public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;
        public void Close() { }
    }

    private sealed class StubDemuxerFactory : IMediaDemuxerFactory
    {
        public IMediaDemuxer Create(IMediaStream stream) => new StubDemuxer();
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult<IMediaDemuxer>(new StubDemuxer());
    }

    private sealed class StubDemuxer : IMediaDemuxer
    {
        private static readonly MediaTrack VideoTrack = new()
        {
            Index = 0,
            Type = TrackType.Video,
            VideoCodec = VideoCodec.H264,
            IsDefault = true,
        };

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [VideoTrack];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(5) };
        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
            => ValueTask.FromResult<MediaPacket?>(null);
        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubVideoDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => new StubVideoDecoder();
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult<IVideoDecoder>(new StubVideoDecoder());
    }

    private sealed class StubVideoDecoder : IVideoDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet) => ValueTask.FromResult<VideoFrame?>(null);
        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}