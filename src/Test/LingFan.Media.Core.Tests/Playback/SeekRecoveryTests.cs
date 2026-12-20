using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// MediaPlayer 定位失败恢复路径的消费恢复不变量测试。
/// </summary>
/// <remarks>
/// <para>失效面：定位编排先刷新管线（复位后保持暂停），再重填包缓冲。若重填失败但恢复路径
/// 重建喂包成功，消费循环必须同步拉起——否则状态仍是 Playing 而管线停暂停，画面永久冻结。</para>
/// <para>确定性构造：解封装器定位成功，重填阶段的首次读取抛一次取消异常（读取消路径不上报
/// 读取故障、不改状态），恢复路径的第二次读取正常吐包。全程替身装配，无真实 I/O 与设备。</para>
/// </remarks>
public sealed class SeekRecoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(trackIndex: 0, data: new byte[] { 1 }, timestamp, duration: TimeSpan.Zero, keyFrame: true);

    /// <summary>
    /// 刷新后重填失败、恢复重建成功时，播放态的消费循环必须恢复（解码到定位后的包）。
    /// </summary>
    [Fact]
    public async Task SeekAsync_WhenRefillCancelledAfterFlush_RecoveryResumesConsumption()
    {
        var videoTrack = new MediaTrack
        {
            Index = 0,
            Type = TrackType.Video,
            VideoCodec = VideoCodec.H264,
            IsDefault = true
        };
        var demuxer = new ScriptedDemuxer(videoTrack, TimeSpan.FromSeconds(60));
        for (int i = 0; i < 20; i++)
            demuxer.Enqueue(Packet(TimeSpan.FromMilliseconds(i * 33)));

        var decoder = new CountingVideoDecoder();
        await using var player = new MediaPlayer(
            new StubStreamFactory(), new StubDemuxerFactory(demuxer),
            new StubDecoderFactory(decoder), audioDecoderFactory: null, subtitleDecoderFactory: null,
            new StubRendererFactory(), audioOutputFactory: null,
            NullLoggerFactory.Instance, NullLogger<MediaPlayer>.Instance);
        // 最快模式：同步器放行所有帧，起播编排不依赖实时节流，测试快速收敛。
        player.Mode = ProcessingMode.Fastest;

        await player.OpenAsync(new StubSource(), Ct);
        player.State.Should().Be(MediaState.Idle);
        await player.PlayAsync();
        player.State.Should().Be(MediaState.Playing);

        // 基线：解码循环确在消费（否则后续断言无意义）
        await WaitUntilAsync(() => decoder.DecodedCount >= 1);
        // 读线程已吐尽脚本、停在阻塞读上：此刻追加脚本无并发访问
        await WaitUntilAsync(() => demuxer.ReadCount >= 21);

        // 定位后的脚本 + 一次性读取消：重填首读失败，恢复路径的再读正常
        for (int i = 0; i < 20; i++)
            demuxer.Enqueue(Packet(TimeSpan.FromSeconds(10) + TimeSpan.FromMilliseconds(i * 33)));
        demuxer.FailNextReadWith(new OperationCanceledException("模拟重填阶段的读取消"));

        MediaErrorEventArgs? seekError = null;
        player.ErrorOccurred += (_, e) =>
        {
            if (e.ErrorCode == MediaErrorCode.SeekFailed)
                seekError = e;
        };

        var act = () => player.SeekAsync(TimeSpan.FromSeconds(10), Ct);
        await act.Should().ThrowAsync<OperationCanceledException>();
        seekError.Should().NotBeNull("定位失败必须上报 SeekFailed");
        player.State.Should().Be(MediaState.Playing, "读取消不改状态，恢复重建成功后状态保持播放");

        // 恢复不变量：喂包重建成功且状态为播放态 → 消费循环必须恢复，解码到定位后的包。
        // 缺陷态下管线停在刷新后的暂停态，定位后的包永远无人解码。
        await WaitUntilAsync(() => decoder.DecodedTimestamps.Any(ts => ts >= TimeSpan.FromSeconds(10)));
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
    /// 脚本化解封装器替身：按序吐包，脚本用尽停在阻塞读；支持一次性读取故障注入。
    /// </summary>
    private sealed class ScriptedDemuxer : IMediaDemuxer
    {
        private readonly Queue<MediaPacket> _script = new();
        private readonly MediaTrack _videoTrack;
        private readonly TimeSpan _duration;
        private volatile Exception? _nextReadFault;
        private int _readCount;

        public ScriptedDemuxer(MediaTrack videoTrack, TimeSpan duration)
        {
            _videoTrack = videoTrack;
            _duration = duration;
        }

        public int ReadCount => Volatile.Read(ref _readCount);

        public ScriptedDemuxer Enqueue(MediaPacket packet)
        {
            _script.Enqueue(packet);
            return this;
        }

        /// <summary>下一次读取抛出指定异常（一次性，抛出后自动清除）。</summary>
        public void FailNextReadWith(Exception exception) => _nextReadFault = exception;

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<MediaTrack> Tracks => [_videoTrack];
        public MediaMetadata Metadata => new() { Duration = _duration };

        public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
        {
            Interlocked.Increment(ref _readCount);

            var fault = _nextReadFault;
            if (fault != null)
            {
                _nextReadFault = null;
                throw fault;
            }

            if (_script.Count > 0)
                return ValueTask.FromResult<MediaPacket?>(_script.Dequeue());

            return BlockAsync(ct);
        }

        public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
            => Task.FromResult(true);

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

    /// <summary>计数视频解码器替身：每包产出一帧，记录解码到的包时间戳。</summary>
    private sealed class CountingVideoDecoder : IVideoDecoder
    {
        private readonly ConcurrentQueue<TimeSpan> _decoded = new();

        public int DecodedCount => _decoded.Count;
        public IReadOnlyList<TimeSpan> DecodedTimestamps => _decoded.ToArray();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }

        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            _decoded.Enqueue(packet.Timestamp);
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
