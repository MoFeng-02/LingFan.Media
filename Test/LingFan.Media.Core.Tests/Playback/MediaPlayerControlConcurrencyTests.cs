using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// MediaPlayer 非阻塞控制面与持锁编排的并发收敛锚定：
/// 启动编排在途时的 Stop 不得被随后发布的 Playing 覆盖，Pause 不得被后续 Start 抹掉；
/// 属性 setter 与释放路径不得并发访问同一音频输出。
/// </summary>
public sealed class MediaPlayerControlConcurrencyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>停止请求在播放启动等待期间到达：最终状态为 Stopped，启动及时退出且不再发布 Playing。</summary>
    [Fact]
    public async Task StopAsync_DuringPlayStartup_FinalStateStaysStopped()
    {
        var (player, demuxer, decoder) = CreateVideoPlayer();
        await player.OpenAsync(new StubSource(), Ct);
        var play = player.PlayAsync();
        await WaitUntilAsync(() => decoder.Entered);

        await player.StopAsync(Ct);
        player.State.Should().Be(MediaState.Stopped);

        // 启动等待被取消：不得等到预滚动/首帧超时才收尾。
        await play.WaitAsync(TimeSpan.FromSeconds(2), Ct);
        player.State.Should().Be(MediaState.Stopped, "停止后启动收尾不得把状态改回 Playing");

        decoder.Release();
        await Task.Delay(100, Ct);
        player.State.Should().Be(MediaState.Stopped);
        await player.DisposeAsync();
    }

    /// <summary>暂停请求在播放启动等待期间到达：启动完成后立即收敛为 Paused，暂停不被后续 Start 抹掉。</summary>
    [Fact]
    public async Task PauseAsync_DuringPlayStartup_FinalStateIsPaused()
    {
        var (player, _, decoder) = CreateVideoPlayer();
        int presented = 0;
        player.VideoFrameAvailable += _ => Interlocked.Increment(ref presented);
        await player.OpenAsync(new StubSource(), Ct);
        var play = player.PlayAsync();
        await WaitUntilAsync(() => decoder.Entered);

        await player.PauseAsync();
        decoder.Release();
        await play.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        player.State.Should().Be(MediaState.Paused, "启动期间的暂停请求必须被收尾应用");
        await Task.Delay(150, Ct);
        int frozen = Volatile.Read(ref presented);
        await Task.Delay(200, Ct);
        Volatile.Read(ref presented).Should().Be(frozen, "Paused 后不得继续呈现新帧");
        await player.DisposeAsync();
    }

    /// <summary>属性 setter 正在访问音频输出时，Dispose 必须等它完成才可释放该输出。</summary>
    [Fact]
    public async Task DisposeAsync_WhileVolumeSetterInOutput_DoesNotDisposeOutputConcurrently()
    {
        var output = new BlockingVolumeAudioOutput();
        var demuxer = new ScriptedDemuxer(AudioTrack(), null);
        var decoder = new PassthroughAudioDecoder();
        var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            videoDecoderFactory: null, new StubAudioDecoderFactory(decoder), subtitleDecoderFactory: null,
            videoRendererFactory: null, new StubAudioOutputFactory(output),
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;
        await player.OpenAsync(new StubSource(), Ct);

        output.BlockVolumeSetter = true;
        var setTask = Task.Factory.StartNew(
            () => player.Volume = 0.5f, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await WaitUntilAsync(() => output.VolumeSetterEntered);
        var disposeTask = Task.Factory.StartNew(
            () => player.DisposeAsync().AsTask(), Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        await Task.Delay(300, Ct);

        disposeTask.IsCompleted.Should().BeFalse("setter 仍在访问音频输出时 Dispose 不得完成");
        output.DisposeCount.Should().Be(0, "不得在 setter 使用音频输出期间释放它");

        output.ReleaseVolumeSetter();
        await setTask.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        output.DisposeCount.Should().Be(1, "setter 结束后 Dispose 应正常释放音频输出");
    }

    private static (MediaPlayer Player, ScriptedDemuxer Demuxer, GatedVideoDecoder Decoder) CreateVideoPlayer()
    {
        var demuxer = new ScriptedDemuxer(VideoTrack(), null);
        var decoder = new GatedVideoDecoder();
        var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubVideoDecoderFactory(decoder), audioDecoderFactory: null, subtitleDecoderFactory: null,
            new StubRendererFactory(), audioOutputFactory: null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;
        return (player, demuxer, decoder);
    }

    private static MediaTrack VideoTrack() => new()
    {
        Index = 0, Type = TrackType.Video, VideoCodec = VideoCodec.H264, IsDefault = true
    };

    private static MediaTrack AudioTrack() => new()
    {
        Index = 0, Type = TrackType.Audio, AudioCodec = AudioCodec.AAC, IsDefault = true
    };

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"条件在 {timeoutMs}ms 内未满足");
            await Task.Delay(10, Ct);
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

    /// <summary>脚本供包解封装器：包时长为零使缓冲按「有字节即就绪」判定；脚本耗尽后阻塞读。</summary>
    private sealed class ScriptedDemuxer : IMediaDemuxer
    {
        private readonly MediaTrack? _videoTrack;
        private readonly MediaTrack? _audioTrack;
        private readonly Queue<MediaPacket> _script = new();
        private int _seq;

        public ScriptedDemuxer(MediaTrack? videoTrack, MediaTrack? audioTrack)
        {
            _videoTrack = videoTrack;
            _audioTrack = audioTrack;
            var trackIndex = videoTrack?.Index ?? audioTrack?.Index ?? 0;
            for (int i = 0; i < 64; i++)
            {
                _script.Enqueue(new MediaPacket(
                    trackIndex, new byte[16], TimeSpan.FromMilliseconds(i * 33),
                    duration: TimeSpan.Zero, keyFrame: true,
                    sampleRate: 48000, channels: 2, format: SampleFormat.S16));
            }
        }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => _videoTrack is not null ? [_videoTrack] : _audioTrack is not null ? [_audioTrack] : [];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(60) };

        public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            lock (_script)
            {
                if (_script.Count > 0)
                    return _script.Dequeue();
            }
            Interlocked.Increment(ref _seq);
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubDemuxerFactory : IMediaDemuxerFactory
    {
        private readonly IMediaDemuxer _demuxer;
        public StubDemuxerFactory(IMediaDemuxer demuxer) => _demuxer = demuxer;
        public IMediaDemuxer Create(IMediaStream stream) => _demuxer;
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult(_demuxer);
    }

    /// <summary>首个 DecodeAsync 钉在门闩上的视频解码器替身；放行后为每个包产出一帧。</summary>
    private sealed class GatedVideoDecoder : IVideoDecoder
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _entered;

        public bool Entered => Volatile.Read(ref _entered) == 1;
        public void Release() => _gate.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }

        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            Interlocked.Exchange(ref _entered, 1);
            _gate.Wait();
            return ValueTask.FromResult<VideoFrame?>(new VideoFrame(2, 2, PixelFormat.BGRA32,
                new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
                packet.Timestamp, TimeSpan.FromMilliseconds(33), true));
        }

        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() => _gate.Dispose();
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class StubVideoDecoderFactory : IVideoDecoderFactory
    {
        private readonly IVideoDecoder _decoder;
        public StubVideoDecoderFactory(IVideoDecoder decoder) => _decoder = decoder;
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => _decoder;
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult(_decoder);
    }

    private sealed class PassthroughAudioDecoder : IAudioDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(AudioCodec codec, AudioSettings settings) { }

        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
        {
            var frame = new AudioFrame(new byte[960 * 4], 48000, 2, SampleFormat.S16,
                packet.Timestamp, TimeSpan.FromMilliseconds(20), 960);
            return ValueTask.FromResult<AudioFrame?>(frame);
        }

        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() { }
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubAudioDecoderFactory : IAudioDecoderFactory
    {
        private readonly IAudioDecoder _decoder;
        public StubAudioDecoderFactory(IAudioDecoder decoder) => _decoder = decoder;
        public IAudioDecoder Create(AudioCodec codec, AudioSettings settings) => _decoder;
        public Task<IAudioDecoder> CreateAsync(AudioCodec codec, AudioSettings settings, CancellationToken ct = default)
            => Task.FromResult(_decoder);
    }

    /// <summary>Volume setter 可被门闩钉住的音频输出替身：验证 setter 与 Dispose 互斥。</summary>
    private sealed class BlockingVolumeAudioOutput : IAudioOutput
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _entered;
        private int _disposeCount;
        private float _volume = 1f;

        public bool BlockVolumeSetter { get; set; }
        public bool VolumeSetterEntered => Volatile.Read(ref _entered) == 1;
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        public void ReleaseVolumeSetter() => _gate.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(int sampleRate, int channels) { }
        public void Submit(AudioFrame frame) { }
        public void Pause() { }
        public void Resume() { }
        public void Flush() { }
        public TimeSpan GetPlaybackPosition() => TimeSpan.Zero;
        public TimeSpan Latency => TimeSpan.Zero;

        public float Volume
        {
            get => _volume;
            set
            {
                if (BlockVolumeSetter)
                {
                    Interlocked.Exchange(ref _entered, 1);
                    _gate.Wait();
                }
                _volume = value;
            }
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            _gate.Dispose();
        }

        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class StubAudioOutputFactory : IAudioOutputFactory
    {
        private readonly IAudioOutput _output;
        public StubAudioOutputFactory(IAudioOutput output) => _output = output;
        public IAudioOutput Create() => _output;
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

    private sealed class StubRendererFactory : IVideoRendererFactory
    {
        public IVideoRenderer Create() => new NoopVideoRenderer();
    }
}
