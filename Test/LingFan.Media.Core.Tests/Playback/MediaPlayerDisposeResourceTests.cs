using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// MediaPlayer 释放路径的原生资源所有权锚定：
/// 消费线程未退出时不得 Flush/Dispose 其仍可能在用的解码器；
/// 渲染器实例归创建它的会话所有，释放时 Detach + Dispose。
/// </summary>
public sealed class MediaPlayerDisposeResourceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 解码钉在不可取消的原生调用内、超过释放 join 超时：Dispose 必须跳过解码器 Flush 与 Dispose，
    /// 避免与在途解码并发访问原生上下文。放行后迟到帧仍归池、不崩溃。
    /// </summary>
    [Fact]
    public async Task DisposeAsync_DecodeStuckPastJoinTimeout_SkipsDecoderFlushAndDispose()
    {
        var decoder = new StuckVideoDecoder();
        var demuxer = new ScriptedDemuxer();
        var player = CreatePlayer(demuxer, decoder, new TrackingRendererFactory());
        await player.OpenAsync(new StubSource(), Ct);
        var play = player.PlayAsync();
        await WaitUntilAsync(() => decoder.Entered);

        var dispose = player.DisposeAsync().AsTask();
        await dispose.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        decoder.FlushCount.Should().Be(0, "消费线程仍在途时不得 Flush 正在使用的解码器");
        decoder.DisposeCount.Should().Be(0, "消费线程仍在途时不得释放仍在使用的原生解码上下文");

        // 放行卡住的解码：迟到帧走正常归还路径，已释放的会话不再崩溃或再次触碰解码器释放。
        decoder.Release();
        await play.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(200, Ct);
        decoder.DisposeCount.Should().Be(0);
    }

    /// <summary>
    /// 工厂每次 Create 返回新实例；Core 会话释放时 Detach + Dispose 自己创建的那一个，工厂不代为释放。
    /// </summary>
    [Fact]
    public async Task DisposeAsync_DisposesOwnRenderer_NewInstancePerCreate()
    {
        var factory = new TrackingRendererFactory();
        var player = CreatePlayer(new ScriptedDemuxer(), new PassthroughVideoDecoder(), factory);
        await player.OpenAsync(new StubSource(), Ct);

        factory.CreatedCount.Should().Be(1);
        var first = factory.Instances[0];
        factory.Create().Should().NotBeSameAs(first, "每次 Create 必须返回新的渲染器实例");

        await player.DisposeAsync();
        first.Disposed.Should().BeTrue("会话释放必须 Dispose 自己创建的渲染器");
        first.DetachCount.Should().BeGreaterThanOrEqualTo(1, "释放渲染器前须先解绑会话资源");
        factory.DisposedCount.Should().Be(0, "工厂不得代为释放调用方拥有的渲染器实例");
    }

    private static MediaPlayer CreatePlayer(IMediaDemuxer demuxer, IVideoDecoder decoder, IVideoRendererFactory rendererFactory)
    {
        var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubVideoDecoderFactory(decoder), audioDecoderFactory: null, subtitleDecoderFactory: null,
            rendererFactory, audioOutputFactory: null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;
        return player;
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

        public ScriptedDemuxer()
        {
            for (int i = 0; i < 64; i++)
            {
                _script.Enqueue(new MediaPacket(
                    0, new byte[16], TimeSpan.FromMilliseconds(i * 33),
                    duration: TimeSpan.Zero, keyFrame: true));
            }
        }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks =>
        [
            new MediaTrack { Index = 0, Type = TrackType.Video, VideoCodec = VideoCodec.H264, IsDefault = true }
        ];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(60) };

        public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            lock (_script)
            {
                if (_script.Count > 0)
                    return _script.Dequeue();
            }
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

    /// <summary>首个 DecodeAsync 钉在门闩上的视频解码器替身，记录 Flush/Dispose 调用。</summary>
    private sealed class StuckVideoDecoder : IVideoDecoder
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _entered;
        private int _flushCount;
        private int _disposeCount;

        public bool Entered => Volatile.Read(ref _entered) == 1;
        public int FlushCount => Volatile.Read(ref _flushCount);
        public int DisposeCount => Volatile.Read(ref _disposeCount);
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

        public ValueTask<VideoFrame?> FlushAsync()
        {
            Interlocked.Increment(ref _flushCount);
            return ValueTask.FromResult<VideoFrame?>(null);
        }

        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            _gate.Dispose();
        }

        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class PassthroughVideoDecoder : IVideoDecoder
    {
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }

        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
            => ValueTask.FromResult<VideoFrame?>(new VideoFrame(2, 2, PixelFormat.BGRA32,
                new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
                packet.Timestamp, TimeSpan.FromMilliseconds(33), true));

        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubVideoDecoderFactory : IVideoDecoderFactory
    {
        private readonly IVideoDecoder _decoder;
        public StubVideoDecoderFactory(IVideoDecoder decoder) => _decoder = decoder;
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => _decoder;
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult(_decoder);
    }

    private sealed class TrackingRenderer : IVideoRenderer
    {
        private int _detachCount;
        private int _disposed;
        public int DetachCount => Volatile.Read(ref _detachCount);
        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Attach(IRenderTarget target) { }

        public void Detach() => Interlocked.Increment(ref _detachCount);

        public void Present(VideoFrame frame) { }
        public void Clear() { }
        public TimeSpan PresentationLatency => TimeSpan.Zero;

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Interlocked.Increment(ref _detachCount);
        }

        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class TrackingRendererFactory : IVideoRendererFactory
    {
        private readonly List<TrackingRenderer> _instances = [];

        public IReadOnlyList<TrackingRenderer> Instances => _instances;
        public int CreatedCount => _instances.Count;
        public int DisposedCount => 0;

        public IVideoRenderer Create()
        {
            var renderer = new TrackingRenderer();
            lock (_instances) _instances.Add(renderer);
            return renderer;
        }
    }
}
