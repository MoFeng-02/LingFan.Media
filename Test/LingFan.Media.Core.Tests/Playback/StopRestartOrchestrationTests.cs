using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// Stop/重播编排的行为锚定（MP-02）：停止必须终止缓冲预读（读线程不得在停止后继续读包 refill），
/// 停止后再次播放走与 Ended 相同的从头重播编排（回绕定位 + 管线复位重启），不得落入故障半态。
/// </summary>
public sealed class StopRestartOrchestrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>停止后读取线程退出：读包计数不再增长（停止前持续读包的流上验证）。</summary>
    [Fact]
    public async Task StopAsync_StopsBufferReader_NoFurtherReads()
    {
        var demuxer = new InfiniteDemuxer();
        await using var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubDecoderFactory(new PassthroughVideoDecoder()), null, null,
            new StubRendererFactory(), null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;

        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        await WaitUntilAsync(() => demuxer.ReadCount > 100);

        await player.StopAsync(Ct);
        player.State.Should().Be(MediaState.Stopped);

        // 停止是异步收敛：给读线程退出留宽限，之后读包计数必须冻结。
        await Task.Delay(200, Ct);
        int frozen = demuxer.ReadCount;
        await Task.Delay(200, Ct);
        demuxer.ReadCount.Should().Be(frozen, "停止后读取线程不得继续读包（缓冲 refill/网络续传）");
    }

    /// <summary>停止后再次播放：从头重播（回绕定位 0），帧重新流动，不落入 Error。</summary>
    [Fact]
    public async Task StopThenPlay_ReplaysFromStart_WithoutError()
    {
        var demuxer = new RewindableDemuxer(packetCount: 40);
        int errors = 0;
        // 帧出口观测走 VideoFrameAvailable（FrameChannel 扇出）：管线唯一帧出口是注入的 sink，
        // 渲染器 stub 的 Present 不在管线路径上（路由在 sink 内完成）。
        int presentCount = 0, zeroPtsCount = 0;

        await using var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubDecoderFactory(new PassthroughVideoDecoder()), null, null,
            new StubRendererFactory(), null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        player.Mode = ProcessingMode.Fastest;
        player.ErrorOccurred += (_, _) => Interlocked.Increment(ref errors);
        player.VideoFrameAvailable += frame =>
        {
            Interlocked.Increment(ref presentCount);
            if (frame.Timestamp == TimeSpan.Zero)
                Interlocked.Increment(ref zeroPtsCount);
        };

        await player.OpenAsync(new StubSource(), Ct);
        await player.PlayAsync();
        await WaitUntilAsync(() => Volatile.Read(ref presentCount) >= 10);

        await player.StopAsync(Ct);
        player.State.Should().Be(MediaState.Stopped);

        await player.PlayAsync();

        // 重播编排必须回绕到起点：定位请求含 0，且 PTS=0 的首帧再次到达帧出口。
        await WaitUntilAsync(() => Volatile.Read(ref zeroPtsCount) >= 2 || player.State == MediaState.Error);
        player.State.Should().Be(MediaState.Playing);
        demuxer.SeekRequests.Should().Contain(TimeSpan.Zero, "停止后重播须回绕解封装器到起点");
        errors.Should().Be(0, "停止后重播不得触发故障（帧队列/包通道须经复位重启）");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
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

    private sealed class StubDemuxerFactory : IMediaDemuxerFactory
    {
        private readonly IMediaDemuxer _demuxer;
        public StubDemuxerFactory(IMediaDemuxer demuxer) => _demuxer = demuxer;
        public IMediaDemuxer Create(IMediaStream stream) => _demuxer;
        public Task<IMediaDemuxer> CreateAsync(IMediaStream stream, CancellationToken ct = default)
            => Task.FromResult(_demuxer);
    }

    /// <summary>
    /// 无限供包的解封装器：每次读取带小延迟（不阻塞、不流末），读包计数即读取线程活跃度。
    /// 延迟使「停止后是否仍在读」可观测：同步瞬时供包会一次灌满有界队列后阻塞在写入上，
    /// 计数同样冻结，无法区分「读线程已停」与「读线程灌满后阻塞」。
    /// </summary>
    private sealed class InfiniteDemuxer : IMediaDemuxer
    {
        private int _readCount;
        public int ReadCount => Volatile.Read(ref _readCount);

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [new MediaTrack
        {
            Index = 0, Type = TrackType.Video, VideoCodec = VideoCodec.H264, IsDefault = true
        }];
        public MediaMetadata Metadata => new() { Duration = TimeSpan.FromSeconds(60) };

        public async ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            int n = Interlocked.Increment(ref _readCount);
            await Task.Delay(5, ct);
            // Duration=0：缓冲就绪按「有字节即就绪」判定（与既有夹具同口径），Open 不等待时长阈值。
            return new MediaPacket(
                0, new byte[] { 1 }, TimeSpan.FromMilliseconds(n * 33), TimeSpan.Zero, true);
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.FromResult(true);
        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>可回绕的脚本解封装器：Seek(0) 重置读位置；脚本用尽后停在阻塞读上等取消。</summary>
    private sealed class RewindableDemuxer : IMediaDemuxer
    {
        private readonly int _packetCount;
        private readonly object _lock = new();
        private int _index;
        private int _readCount;

        public RewindableDemuxer(int packetCount) => _packetCount = packetCount;

        public List<TimeSpan> SeekRequests { get; } = [];
        public int ReadCount => Volatile.Read(ref _readCount);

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
            lock (_lock)
            {
                if (_index < _packetCount)
                {
                    int i = _index++;
                    // 每次读取返回新包：包会被解码循环 Dispose，重播不得复用已释放实例。
                    // Duration=0：缓冲就绪按「有字节即就绪」判定，Open 不等待时长阈值。
                    return ValueTask.FromResult<MediaPacket?>(new MediaPacket(
                        0, new byte[] { 1 }, TimeSpan.FromMilliseconds(i * 33), TimeSpan.Zero, true));
                }
            }
            return BlockAsync(ct);
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
        {
            lock (_lock)
            {
                SeekRequests.Add(position);
                if (position == TimeSpan.Zero)
                    _index = 0;
            }
            return Task.FromResult(true);
        }

        public void Close() { }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static async ValueTask<MediaPacket?> BlockAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }
    }

    /// <summary>逐包产帧的解码器（帧时间戳沿用包时间戳）。</summary>
    private sealed class PassthroughVideoDecoder : IVideoDecoder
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

    private sealed class NoopRenderer : IVideoRenderer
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
        public IVideoRenderer Create() => new NoopRenderer();
    }
}
