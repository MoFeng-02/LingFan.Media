using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 播放器暂停/恢复对 IPausableDemuxer 能力的透传接线：
/// 内部时钟自走的解封装器必须随 Pause/Play 收到暂停态，否则暂停期丢帧、恢复跳前。
/// </summary>
public sealed class PausableDemuxerWiringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>PauseAsync 透传暂停、PlayAsync 透传恢复。</summary>
    [Fact]
    public async Task PauseAndPlay_ForwardPausedStateToPausableDemuxer()
    {
        var demuxer = new PausableScriptedDemuxer();
        for (int i = 0; i < 20; i++)
            demuxer.Enqueue(new MediaPacket(0, new byte[] { 1 }, TimeSpan.FromMilliseconds(i * 33), TimeSpan.Zero, true));

        await using var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            videoDecoderFactory: null, audioDecoderFactory: null, subtitleDecoderFactory: null,
            videoRendererFactory: null, audioOutputFactory: null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);

        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        demuxer.LastPaused.Should().BeFalse("播放态不得暂停内部时钟");

        await player.PauseAsync();
        demuxer.LastPaused.Should().BeTrue("PauseAsync 须透传暂停到内部时钟");

        await player.PlayAsync();
        demuxer.LastPaused.Should().BeFalse("PlayAsync 须透传恢复");
    }

    private sealed class PausableScriptedDemuxer : IMediaDemuxer, IPausableDemuxer
    {
        private readonly Queue<MediaPacket> _script = new();

        public bool? LastPaused { get; private set; }

        public void Enqueue(MediaPacket packet) => _script.Enqueue(packet);

        public void SetPaused(bool paused) => LastPaused = paused;

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(60) };

        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            if (_script.Count > 0)
                return ValueTask.FromResult<MediaPacket?>(_script.Dequeue());
            return BlockAsync(ct);
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async ValueTask<MediaPacket?> BlockAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }
    }

    private sealed class StubSource : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.File;
        public string Identifier => "stub.mp4";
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

    private sealed class StubStreamFactory : IMediaStreamFactory
    {
        public IMediaStream Create(IMediaSource source) => new StubStream();
        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromResult<IMediaStream>(new StubStream());
    }

    private sealed class StubDemuxerFactory : IMediaDemuxerFactory
    {
        private readonly IMediaDemuxer _demuxer;
        public StubDemuxerFactory(IMediaDemuxer demuxer) => _demuxer = demuxer;
        public IMediaDemuxer Create(IMediaStream stream) => _demuxer;
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult(_demuxer);
    }
}
