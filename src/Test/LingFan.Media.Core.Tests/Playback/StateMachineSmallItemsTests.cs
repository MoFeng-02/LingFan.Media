using System.Diagnostics;
using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 状态机小项修复的行为锚定：Open 回灌先于 Open 的设置（MP-04）、
/// 播放失败收敛到 Error（MP-01）、管线宿主分离后退订旧管线事件（MPH-01）。
/// </summary>
public sealed class StateMachineSmallItemsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(0, new byte[] { 1 }, timestamp, TimeSpan.Zero, true);

    /// <summary>Open 前设置的音量/静音/倍速在新会话生效（直用工厂不经 Fallback 回灌）。</summary>
    [Fact]
    public async Task OpenAsync_ReplaysPreOpenVolumeMuteAndRate()
    {
        var demuxer = new ScriptedDemuxer(blockWhenExhausted: true);
        for (int i = 0; i < 20; i++)
            demuxer.Enqueue(Packet(TimeSpan.FromMilliseconds(i * 33)));
        var output = new RecordingAudioOutput();

        await using var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubDecoderFactory(new CountingVideoDecoder()), null, null,
            new StubRendererFactory(), new StubAudioOutputFactory(output),
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;
        player.Volume = 0.5f;
        player.IsMuted = true;
        player.PlaybackRate = 2f;

        await player.OpenAsync(new StubSource(), Ct);

        // 静音回灌：输出音量为 0；解除静音后回到设定音量
        output.Volume.Should().Be(0f);
        player.IsMuted = false;
        output.Volume.Should().Be(0.5f);

        // 倍速回灌：主时钟按 2x 推进——推进 0.5s 媒体时间的墙钟耗时应显著小于 1x 的 500ms
        await player.PlayAsync();
        var sw = Stopwatch.StartNew();
        await WaitUntilAsync(() => player.Position >= TimeSpan.FromSeconds(0.5));
        sw.ElapsedMilliseconds.Should().BeLessThan(400, "倍速 2 应使主时钟以 2 倍速推进");
    }

    /// <summary>重播定位失败时 PlayAsync 收敛到 Error（状态与管线对齐，不留 Ended 假标签）。</summary>
    [Fact]
    public async Task PlayAsync_WhenReplaySeekFails_TransitionsToError()
    {
        var demuxer = new ScriptedDemuxer(blockWhenExhausted: false);
        for (int i = 0; i < 10; i++)
            demuxer.Enqueue(Packet(TimeSpan.FromMilliseconds(i * 33)));

        await using var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubDecoderFactory(new CountingVideoDecoder()), null, null,
            new StubRendererFactory(), null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;

        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        await WaitUntilAsync(() => player.State == MediaState.Ended);

        demuxer.SeekResult = false;
        await player.PlayAsync(); // 重播定位失败：内部吞异常上报，状态须收敛

        player.State.Should().Be(MediaState.Error);
    }

    /// <summary>宿主分离后旧管线晚到故障不再转发（退订切断污染链）。</summary>
    [Fact]
    public async Task Detach_OldPipelineLateFault_DoesNotForward()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        var decoder = new GatedFaultDecoder();
        var clock = new MediaClock();
        var pipeline = new VideoPipeline(
            packetQueue, decoder, new NoopVideoRenderer(), new FrameQueue(),
            new Synchronizer(clock, TimeSpan.Zero), clock,
            NullLogger<VideoPipeline>.Instance);

        var host = new MediaPipelineHost();
        host.Attach(pipeline, null);
        int faults = 0;
        host.PlaybackFaulted += (_, _) => Interlocked.Increment(ref faults);

        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        pipeline.Start();
        await WaitUntilAsync(() => decoder.Entered);

        host.Detach();
        decoder.Release(); // 解码抛错 → 旧管线 Faulted

        await Task.Delay(300, Ct); // 若仍订阅，故障转发此刻必已发生
        faults.Should().Be(0, "分离后旧管线故障不得污染宿主");

        pipeline.Stop();
        pipeline.Dispose();
    }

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

    private sealed class ScriptedDemuxer : IMediaDemuxer
    {
        private readonly Queue<MediaPacket> _script = new();
        private readonly bool _blockWhenExhausted;
        private int _readCount;

        public ScriptedDemuxer(bool blockWhenExhausted) => _blockWhenExhausted = blockWhenExhausted;

        public bool SeekResult { get; set; } = true;
        public int ReadCount => Volatile.Read(ref _readCount);

        public void Enqueue(MediaPacket packet) => _script.Enqueue(packet);

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [new MediaTrack
        {
            Index = 0, Type = TrackType.Video, VideoCodec = VideoCodec.H264, IsDefault = true
        }];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(60) };

        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _readCount);
            if (_script.Count > 0)
                return ValueTask.FromResult<MediaPacket?>(_script.Dequeue());
            return _blockWhenExhausted ? BlockAsync(ct) : ValueTask.FromResult<MediaPacket?>(null);
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
            => Task.FromResult(SeekResult);

        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async ValueTask<MediaPacket?> BlockAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }
    }

    private sealed class StubDemuxerFactory : IMediaDemuxerFactory
    {
        private readonly IMediaDemuxer _demuxer;
        public StubDemuxerFactory(IMediaDemuxer demuxer) => _demuxer = demuxer;
        public IMediaDemuxer Create(IMediaStream stream) => _demuxer;
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult(_demuxer);
    }

    private sealed class CountingVideoDecoder : IVideoDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet) =>
            ValueTask.FromResult<VideoFrame?>(new VideoFrame(2, 2, PixelFormat.BGRA32,
                new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
                packet.Timestamp, TimeSpan.FromMilliseconds(33), true));
        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubDecoderFactory : IVideoDecoderFactory
    {
        private readonly IVideoDecoder _decoder;
        public StubDecoderFactory(IVideoDecoder decoder) => _decoder = decoder;
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => _decoder;
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult(_decoder);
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

    private sealed class RecordingAudioOutput : IAudioOutput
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

    private sealed class StubAudioOutputFactory : IAudioOutputFactory
    {
        private readonly IAudioOutput _output;
        public StubAudioOutputFactory(IAudioOutput output) => _output = output;
        public IAudioOutput Create() => _output;
    }

    /// <summary>首次解码阻塞在门闩上，释放后抛错——构造「分离后旧管线晚到故障」窗口。</summary>
    private sealed class GatedFaultDecoder : IVideoDecoder
    {
        private readonly ManualResetEventSlim _gate = new(false);
        public bool Entered { get; private set; }

        public void Release() => _gate.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            Entered = true;
            _gate.Wait();
            throw new InvalidOperationException("解码故障");
        }
        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() => _gate.Dispose();
        public ValueTask DisposeAsync() { _gate.Dispose(); return ValueTask.CompletedTask; }
    }
}
