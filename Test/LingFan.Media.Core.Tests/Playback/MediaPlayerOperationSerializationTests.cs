using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// MediaPlayer 操作级串行化的确定性锚定：
/// 并发 Seek 必须互斥（不得交错「停读/清缓冲/重填」）；Dispose 必须等在途操作收尾；
/// 重播（Ended->Playing）持锁内调定位不得自死锁。
/// 窗口用门闩解封装器替身构造：定位钉在 demuxer.SeekAsync 内，观察第二个操作是否被阻断。
/// </summary>
public sealed class MediaPlayerOperationSerializationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 首个定位钉在解封装器内时，第二个定位不得进入解封装器（操作锁互斥）。
    /// 失败证明并发定位交错踩踏缓冲/管线复位。
    /// </summary>
    [Fact]
    public async Task SeekAsync_ConcurrentSecondSeek_WaitsForFirstToFinish()
    {
        var (player, demuxer, decoder) = CreatePlayer(gateSeek: true, eofWhenEmpty: false, syntheticWhenEmpty: true);
        await using var _ = player;
        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        await WaitUntilAsync(() => decoder.DecodedCount >= 1);

        // 缺陷态（无操作锁）下并发定位会经恢复路径互取消对方读线程形成活锁：
        // 用独立取消源，断言失败时取消两路定位使其快速收敛，不挂起清理。
        using var seekCts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var seek1 = player.SeekAsync(TimeSpan.FromSeconds(10), seekCts.Token);
        try
        {
            await WaitUntilAsync(() => demuxer.SeekEnterCount == 1,
                context: $"seek1 未进入解封装器：ReadCount={demuxer.ReadCount} Decoded={decoder.DecodedCount} Seek1Status={seek1.Status}");

            var seek2 = player.SeekAsync(TimeSpan.FromSeconds(20), seekCts.Token);
            await Task.Delay(300, Ct);
            demuxer.SeekEnterCount.Should().Be(1, "首个定位未完成时第二个定位不得进入解封装器");

            // 断言通过后放行门闩：seek1 收尾 -> seek2 取锁进入（门闩已放行）-> 两路收敛。
            demuxer.ReleaseSeekGate();
            var all = Task.WhenAll(seek1, seek2);
            try
            {
                await all.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(
                    $"定位未收敛：seek1={seek1.Status} seek2={seek2.Status} count={demuxer.SeekEnterCount} state={player.State}");
            }
            player.State.Should().Be(MediaState.Playing);
        }
        finally
        {
            // 缺陷态下断言可能先抛：放行门闩并取消，让在途定位收敛。
            demuxer.ReleaseSeekGate();
            seekCts.Cancel();
        }
    }

    /// <summary>
    /// 在途定位未完成时 Dispose 不得完成（有界等锁）；放行后 Dispose 收敛，新操作拒绝。
    /// 失败证明释放与装配/拆卸竞态（释放踩在半态会话上）。
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhileSeekInFlight_WaitsForSeekBeforeDisposing()
    {
        var (player, demuxer, decoder) = CreatePlayer(gateSeek: true, eofWhenEmpty: false, syntheticWhenEmpty: true);
        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        await WaitUntilAsync(() => decoder.DecodedCount >= 1);

        var seek = player.SeekAsync(TimeSpan.FromSeconds(10), Ct);
        await WaitUntilAsync(() => demuxer.SeekEnterCount == 1);

        var dispose = player.DisposeAsync().AsTask();
        await Task.Delay(500, Ct);
        dispose.IsCompleted.Should().BeFalse("在途定位未完成时 Dispose 必须等待（不得释放半态会话）");

        demuxer.ReleaseSeekGate();
        await seek.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await dispose.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var act = () => player.PlayAsync();
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>
    /// 重播（Ended->Playing）在操作锁内直调定位体，不得自死锁；重播后消费恢复。
    /// 失败证明持锁内重入公开定位入口（同锁等待永不返回）。
    /// </summary>
    [Fact]
    public async Task PlayAsync_ReplayFromEnded_DoesNotSelfDeadlock()
    {
        var (player, demuxer, decoder) = CreatePlayer(gateSeek: false, eofWhenEmpty: true);
        await using var _ = player;
        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        await WaitUntilAsync(() => player.State == MediaState.Ended, timeoutMs: 10000);
        decoder.DecodedCount.Should().Be(20, "首播恰解码脚本的 20 包");

        for (int i = 0; i < 20; i++)
            demuxer.Enqueue(Packet(TimeSpan.FromMilliseconds(i * 33)));

        // 看门狗：自死锁时 PlayAsync 永不返回，5s 上限判失败。
        await player.PlayAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        player.State.Should().Be(MediaState.Playing);
        await WaitUntilAsync(() => decoder.DecodedCount >= 21);
    }

    private static (MediaPlayer Player, GatedDemuxer Demuxer, CountingVideoDecoder Decoder) CreatePlayer(
        bool gateSeek, bool eofWhenEmpty, bool syntheticWhenEmpty = false)
    {
        var videoTrack = new MediaTrack
        {
            Index = 0,
            Type = TrackType.Video,
            VideoCodec = VideoCodec.H264,
            IsDefault = true
        };
        var demuxer = new GatedDemuxer(videoTrack, TimeSpan.FromSeconds(60), gateSeek, eofWhenEmpty, syntheticWhenEmpty);
        for (int i = 0; i < 20; i++)
            demuxer.Enqueue(Packet(TimeSpan.FromMilliseconds(i * 33)));
        var decoder = new CountingVideoDecoder();
        var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubDecoderFactory(decoder), audioDecoderFactory: null, subtitleDecoderFactory: null,
            new StubRendererFactory(), audioOutputFactory: null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        // 最快模式：同步器放行所有帧，起播/收尾编排不依赖实时节流，测试快速收敛。
        player.Mode = ProcessingMode.Fastest;
        return (player, demuxer, decoder);
    }

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(trackIndex: 0, data: new byte[] { 1 }, timestamp, duration: TimeSpan.Zero, keyFrame: true);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000, string? context = null)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"条件在 {timeoutMs}ms 内未满足{(context is null ? "" : $"（{context}）")}");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>只带类型与标识符的媒体源，不触达 I/O。</summary>
    private sealed class StubSource : IMediaSource
    {
        public MediaSourceType Type => MediaSourceType.File;
        public string Identifier => "stub.mp4";
    }

    /// <summary>无 I/O 的透传流替身：解封装器替身不读取流内容。</summary>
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

    /// <summary>
    /// 门闩解封装器替身：定位可钉在门闩上（记录进入次数）；脚本用尽后按配置吐 EOF、
    /// 持续生成合成包（定位重填永不缺数据，StartAsync 的 Ready 等待必然收敛）或阻塞读。
    /// </summary>
    private sealed class GatedDemuxer : IMediaDemuxer
    {
        private readonly Queue<MediaPacket> _script = new();
        private readonly MediaTrack _videoTrack;
        private readonly TimeSpan _duration;
        private readonly ManualResetEventSlim _seekGate;
        private readonly bool _eofWhenEmpty;
        private readonly bool _syntheticWhenEmpty;
        private int _seekEnterCount;
        private int _readCount;
        private int _syntheticSeq;

        public GatedDemuxer(MediaTrack videoTrack, TimeSpan duration, bool gateSeek, bool eofWhenEmpty, bool syntheticWhenEmpty)
        {
            _videoTrack = videoTrack;
            _duration = duration;
            _seekGate = new ManualResetEventSlim(!gateSeek);
            _eofWhenEmpty = eofWhenEmpty;
            _syntheticWhenEmpty = syntheticWhenEmpty;
        }

        public int SeekEnterCount => Volatile.Read(ref _seekEnterCount);
        public int ReadCount => Volatile.Read(ref _readCount);
        public void ReleaseSeekGate() => _seekGate.Set();

        public void Enqueue(MediaPacket packet)
        {
            lock (_script) _script.Enqueue(packet);
        }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [_videoTrack];
        public MediaMetadata Metadata => new() { Duration = _duration };

        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _readCount);
            lock (_script)
            {
                if (_script.Count > 0)
                    return ValueTask.FromResult<MediaPacket?>(_script.Dequeue());
            }
            if (_eofWhenEmpty)
                return ValueTask.FromResult<MediaPacket?>(null);
            if (_syntheticWhenEmpty)
            {
                int seq = Interlocked.Increment(ref _syntheticSeq);
                return ValueTask.FromResult<MediaPacket?>(new MediaPacket(
                    trackIndex: 0, data: new byte[] { 1 },
                    TimeSpan.FromSeconds(10) + TimeSpan.FromMilliseconds(seq * 33),
                    duration: TimeSpan.FromMilliseconds(33), keyFrame: true));
            }
            return BlockAsync(ct);
        }

        public async Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _seekEnterCount);
            // 门闩等待放线程池：替身不得同步阻塞调用线程（无锁缺陷态下第二个定位
            // 会在调用线程上同步进入本方法，同步等待会挂起测试编排本身）。
            await Task.Run(() => _seekGate.Wait(), ct);
            return true;
        }

        public void Close() { }
        public void Dispose() => _seekGate.Dispose();
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }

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

    /// <summary>计数视频解码器替身：每包产出一帧。</summary>
    private sealed class CountingVideoDecoder : IVideoDecoder
    {
        private int _decodedCount;
        public int DecodedCount => Volatile.Read(ref _decodedCount);

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }

        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            Interlocked.Increment(ref _decodedCount);
            VideoFrame frame = new(2, 2, PixelFormat.BGRA32,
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

    private sealed class StubDecoderFactory : IVideoDecoderFactory
    {
        private readonly IVideoDecoder _decoder;
        public StubDecoderFactory(IVideoDecoder decoder) => _decoder = decoder;
        public IVideoDecoder Create(VideoCodec codec, VideoSettings settings) => _decoder;
        public Task<IVideoDecoder> CreateAsync(VideoCodec codec, VideoSettings settings, CancellationToken ct = default)
            => Task.FromResult(_decoder);
    }

    /// <summary>无操作渲染器替身：呈现即消费，无真实上屏。</summary>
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
