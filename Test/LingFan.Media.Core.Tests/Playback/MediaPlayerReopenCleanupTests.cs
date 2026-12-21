using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 重复打开（以及打开失败）会话清理锚定：旧会话的对象、事件与字段必须在新会话开始前失效。
/// 重开失败时公开元数据回到未打开口径；从音视频媒体切到纯视频媒体后，新会话的播放编排
/// 不得再触碰上一会话已释放的音频管线与输出。
/// </summary>
public sealed class MediaPlayerReopenCleanupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 成功打开后再次打开失败：会话、时长与位置回到未打开口径，状态为 Error。
    /// 失败证明失败重开会话仍指向上一媒体，调用方读到过期元数据。
    /// </summary>
    [Fact]
    public async Task OpenAsync_ReopenFailsAfterSuccessfulOpen_ClearsSessionAndMetadata()
    {
        var good = new ScriptedDemuxer(MediaFacts.VideoOnly(TimeSpan.FromSeconds(30)), synthetic: false);
        var bad = new ScriptedDemuxer(MediaFacts.VideoOnly(TimeSpan.FromSeconds(10)), synthetic: false,
            openException: new InvalidOperationException("损坏的媒体源"));
        var (player, _) = CreatePlayer(good, bad);

        await using var _dispose = player;
        await player.OpenAsync(new TestSource("good.mp4"), Ct);
        player.Session.Should().NotBeNull();
        player.Duration.Should().Be(TimeSpan.FromSeconds(30));

        var act = () => player.OpenAsync(new TestSource("bad.mp4"), Ct);

        await act.Should().ThrowAsync<InvalidOperationException>();
        player.State.Should().Be(MediaState.Error);
        player.Session.Should().BeNull("打开失败后不得继续暴露上一媒体的会话");
        player.Duration.Should().Be(TimeSpan.Zero, "打开失败后不得继续暴露上一媒体的时长");
        player.Position.Should().Be(TimeSpan.Zero);
    }

    /// <summary>
    /// 从音视频媒体重开到纯视频媒体：旧音频输出被释放，新会话播放不再启动已释放的旧音频管线。
    /// 失败证明旧会话字段残留，新宿主仍绑定旧管线（播放收敛为 Error 而非 Playing）。
    /// </summary>
    [Fact]
    public async Task OpenAsync_ReopenFromAvToVideoOnly_PlaysFromNewSessionOnly()
    {
        var av = new ScriptedDemuxer(MediaFacts.VideoAndAudio(TimeSpan.FromSeconds(30)), synthetic: false);
        var videoOnly = new ScriptedDemuxer(MediaFacts.VideoOnly(TimeSpan.FromSeconds(60)), synthetic: true);
        var (player, tracker) = CreatePlayer(av, videoOnly);

        await using var _dispose = player;
        await player.OpenAsync(new TestSource("av.mp4"), Ct);
        var firstSession = player.Session;
        tracker.Created.Should().ContainSingle("音视频媒体装配了首个音频输出");
        var firstOutput = tracker.Created[0];

        await player.OpenAsync(new TestSource("video-only.mp4"), Ct);

        firstOutput.IsDisposed.Should().BeTrue("重开时旧会话的音频输出必须被释放");
        player.Session.Should().NotBeNull();
        player.Session.Should().NotBeSameAs(firstSession);

        await player.PlayAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);
        player.State.Should().Be(MediaState.Playing, "纯视频新会话不得触碰已释放的旧音频管线");

        await WaitUntilAsync(() => player.VideoDroppedFrames == 0 && player.State == MediaState.Playing, 2000);
        player.State.Should().Be(MediaState.Playing);
    }

    private static (MediaPlayer Player, TrackingAudioOutputTracker Tracker) CreatePlayer(
        IMediaDemuxer goodOrAvDemuxer, IMediaDemuxer badOrVideoOnlyDemuxer)
    {
        var streams = new TaggedStreamFactory();
        var demuxers = new TaggedDemuxerFactory(goodOrAvDemuxer, badOrVideoOnlyDemuxer);
        var tracker = new TrackingAudioOutputTracker();
        var player = new MediaPlayer(
            streams, demuxers,
            new SimpleVideoDecoderFactory(), new SimpleAudioDecoderFactory(),
            subtitleDecoderFactory: null,
            new NoopRendererFactory(), tracker,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;
        return (player, tracker);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"条件在 {timeoutMs}ms 内未满足");
            await Task.Delay(10, Ct);
        }
    }

    private sealed record MediaFacts(IReadOnlyList<MediaTrack> Tracks, TimeSpan Duration)
    {
        public static MediaFacts VideoOnly(TimeSpan duration) =>
            new([VideoTrack(0)], duration);

        public static MediaFacts VideoAndAudio(TimeSpan duration) =>
            new([VideoTrack(0), AudioTrack(1)], duration);

        private static MediaTrack VideoTrack(int index) => new()
        {
            Index = index,
            Type = TrackType.Video,
            VideoCodec = VideoCodec.H264,
            IsDefault = true,
        };

        private static MediaTrack AudioTrack(int index) => new()
        {
            Index = index,
            Type = TrackType.Audio,
            AudioCodec = AudioCodec.AAC,
            IsDefault = true,
        };
    }

    private sealed class TestSource(string identifier) : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.File;
        public string Identifier => identifier;
    }

    /// <summary>按源标识打标签的空流：解封装器替身不读取流内容。</summary>
    private sealed class TaggedStream(string tag) : IMediaStream
    {
        public string Tag => tag;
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

    private sealed class TaggedStreamFactory : IMediaStreamFactory
    {
        public IMediaStream Create(IMediaSource source) => new TaggedStream(source.Identifier);
        public Task<IMediaStream> CreateAsync(IMediaSource source, CancellationToken ct = default)
            => Task.FromResult(Create(source));
    }

    private sealed class TaggedDemuxerFactory(IMediaDemuxer first, IMediaDemuxer second) : IMediaDemuxerFactory
    {
        public IMediaDemuxer Create(IMediaStream stream) =>
            stream is TaggedStream { Tag: "good.mp4" or "av.mp4" } ? first : second;
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult(Create(stream));
    }

    /// <summary>
    /// 脚本化解封装器替身：可指定轨道与时长、打开时抛错、以及持续合成视频包保持播放态。
    /// </summary>
    private sealed class ScriptedDemuxer(MediaFacts facts, bool synthetic, Exception? openException = null) : IMediaDemuxer
    {
        private int _seq;

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) =>
            openException is null ? Task.CompletedTask : Task.FromException(openException);
        public IReadOnlyList<MediaTrack> Tracks => facts.Tracks;
        public MediaMetadata Metadata => new() { Duration = facts.Duration };

        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            if (!synthetic)
                return ValueTask.FromResult<MediaPacket?>(null);
            ct.ThrowIfCancellationRequested();
            int seq = Interlocked.Increment(ref _seq);
            var packet = new MediaPacket(
                trackIndex: 0, data: new byte[] { 1 },
                TimeSpan.FromMilliseconds(seq * 33), duration: TimeSpan.FromMilliseconds(33), keyFrame: true);
            return ValueTask.FromResult<MediaPacket?>(packet);
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SimpleVideoDecoderFactory : IVideoDecoderFactory
    {
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => new SimpleVideoDecoder();
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult<IVideoDecoder>(new SimpleVideoDecoder());
    }

    private sealed class SimpleVideoDecoder : IVideoDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            var frame = new VideoFrame(2, 2, PixelFormat.BGRA32,
                new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
                packet.Timestamp, TimeSpan.FromMilliseconds(33), true);
            return ValueTask.FromResult<VideoFrame?>(frame);
        }
        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SimpleAudioDecoderFactory : IAudioDecoderFactory
    {
        public IAudioDecoder Create(AudioCodec codec, AudioSettings settings) => new SimpleAudioDecoder();
        public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
            => Task.FromResult<IAudioDecoder>(new SimpleAudioDecoder());
    }

    private sealed class SimpleAudioDecoder : IAudioDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(AudioCodec codec, AudioSettings settings) { }
        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet) => ValueTask.FromResult<AudioFrame?>(null);
        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() { }
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopRendererFactory : IVideoRendererFactory
    {
        public IVideoRenderer Create() => new NoopVideoRenderer();
    }

    private sealed class NoopVideoRenderer : IVideoRenderer
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Attach(IRenderTarget target) { }
        public void Detach() { }
        public void Present(VideoFrame frame) { }
        public void Clear() { }
        public TimeSpan PresentationLatency => TimeSpan.Zero;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>记录每次创建的音频输出；释放后访问音量即抛 ObjectDisposedException。</summary>
    private sealed class TrackingAudioOutputTracker : IAudioOutputFactory
    {
        public List<TrackingAudioOutput> Created { get; } = [];

        public IAudioOutput Create()
        {
            var output = new TrackingAudioOutput();
            Created.Add(output);
            return output;
        }
    }

    private sealed class TrackingAudioOutput : IAudioOutput
    {
        private float _volume = 1f;

        public bool IsDisposed { get; private set; }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(int sampleRate, int channels) => ObjectDisposedException.ThrowIf(IsDisposed, this);
        public void Submit(AudioFrame frame) => ObjectDisposedException.ThrowIf(IsDisposed, this);
        public void Pause() => ObjectDisposedException.ThrowIf(IsDisposed, this);
        public void Resume() => ObjectDisposedException.ThrowIf(IsDisposed, this);
        public void Flush() => ObjectDisposedException.ThrowIf(IsDisposed, this);
        public TimeSpan GetPlaybackPosition() => TimeSpan.Zero;
        public TimeSpan Latency => TimeSpan.Zero;
        public float Volume
        {
            get => _volume;
            set { ObjectDisposedException.ThrowIf(IsDisposed, this); _volume = value; }
        }
        public void Dispose() => IsDisposed = true;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
