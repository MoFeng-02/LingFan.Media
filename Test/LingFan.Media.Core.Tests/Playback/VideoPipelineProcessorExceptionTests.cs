using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 视频后处理链异常路径的帧所有权：处理器抛出异常时管线释放当前输入帧并走既有故障通道，
/// 不吞异常、不泄漏帧，也不把故障误报为自然完成。
/// </summary>
public sealed class VideoPipelineProcessorExceptionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 处理器未自行释放输入帧就抛异常：管线兜底把该帧归还帧池，Faulted 收到原异常，不触发 Completed。
    /// 失败证明异常路径只上报 Faulted 而不归还 decodedFrame，帧壳与资源泄漏。
    /// </summary>
    [Fact]
    public async Task ProcessorThrows_ReturnsInputFrameToPoolAndFaultsPipeline()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new SingleFrameDecoder();
        var pool = new CountingPool();
        var frameQueue = new FrameQueue();
        var faulted = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int completed = 0;

        Func<VideoFrame, VideoFrame?>[] processors =
        [
            frame => throw new InvalidOperationException("post-process failure")
        ];

        await using var pipeline = new VideoPipeline(
            packetQueue, decoder, new NoopRenderer(), frameQueue,
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool, processors);
        pipeline.Faulted += (_, ex) => faulted.TrySetResult(ex);
        pipeline.Completed += (_, _) => Interlocked.Increment(ref completed);

        pipeline.Start();
        pipeline.SignalAudioReady();

        var error = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        error.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("post-process failure");
        decoder.ProducedFrame.Should().NotBeNull();
        decoder.ProducedFrame!.IsDisposed.Should().BeTrue("异常路径归还帧池须释放输入帧资源");
        pool.ReturnCount.Should().Be(1, "当前输入帧须归还帧池一次");
        frameQueue.Count.Should().Be(0);
        frameQueue.IsCompleted.Should().BeTrue("故障收尾关闭帧队列");
        Volatile.Read(ref completed).Should().Be(0, "故障不得误报为自然完成");
    }

    /// <summary>
    /// 前一处理器已替换帧并释放原帧，后一处理器释放其输入后再抛异常：
    /// 管线兜底归还的是当前输入（中间帧）而非旧帧，幂等释放不崩溃且只归还一次。
    /// </summary>
    [Fact]
    public async Task ProcessorThrowsAfterReplacement_ReturnsIntermediateFrameToPool()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new SingleFrameDecoder();
        var pool = new CountingPool();
        var frameQueue = new FrameQueue();
        var faulted = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        VideoFrame? replacement = null;

        Func<VideoFrame, VideoFrame?>[] processors =
        [
            frame =>
            {
                replacement = new VideoFrame(2, 2, PixelFormat.BGRA32,
                    new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
                    frame.Timestamp, frame.Duration, frame.KeyFrame);
                frame.Dispose();
                return replacement;
            },
            frame =>
            {
                frame.Dispose();
                throw new InvalidOperationException("second stage failure");
            }
        ];

        await using var pipeline = new VideoPipeline(
            packetQueue, decoder, new NoopRenderer(), frameQueue,
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool, processors);
        pipeline.Faulted += (_, ex) => faulted.TrySetResult(ex);

        pipeline.Start();
        pipeline.SignalAudioReady();

        var error = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        error.Message.Should().Be("second stage failure");
        decoder.ProducedFrame!.IsDisposed.Should().BeTrue("原解码帧已由前一处理器释放");
        replacement.Should().NotBeNull();
        replacement!.IsDisposed.Should().BeTrue("中间帧已由后一处理器释放");
        pool.ReturnCount.Should().Be(1, "管线兜底只归还当前输入帧一次");
    }

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(0, new byte[] { 1 }, timestamp, TimeSpan.FromMilliseconds(33), true);

    /// <summary>立即产出一帧、排空返回 null 的解码替身，记录产出的帧以便断言释放。</summary>
    private sealed class SingleFrameDecoder : IVideoDecoder
    {
        private int _calls;

        public VideoFrame? ProducedFrame { get; private set; }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }

        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                ProducedFrame = new VideoFrame(2, 2, PixelFormat.BGRA32,
                    new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
                    packet.Timestamp, TimeSpan.FromMilliseconds(33), true);
                return ValueTask.FromResult<VideoFrame?>(ProducedFrame);
            }
            return ValueTask.FromResult<VideoFrame?>(null);
        }

        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>计数池：归还即计数并释放帧（验证泄漏对账）。</summary>
    private sealed class CountingPool : IFramePool<VideoFrame>
    {
        private int _returnCount;

        public int ReturnCount => Volatile.Read(ref _returnCount);

        public VideoFrame Rent() => throw new NotSupportedException("本替身只观测归还。");

        public void Return(VideoFrame frame)
        {
            Interlocked.Increment(ref _returnCount);
            frame.Dispose();
        }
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
}
