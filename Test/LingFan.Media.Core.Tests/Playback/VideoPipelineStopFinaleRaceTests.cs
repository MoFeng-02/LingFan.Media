using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 视频管线停止/时长收尾的窄窗口竞态锚定（VP-01/VP-02）：
/// 用户 Stop 不得被呈现循环误判为自然完成（假 Ended）；
/// 收尾关闭帧队列后解码侧入队失败属正常退场，不得误报 Faulted，帧须归还。
/// 窗口用阻塞替身确定性构造：主时钟读取阻塞把呈现循环停在「取消检查之后、队空判定之前」；
/// 解码门闩把解码循环停在「入队之前」。
/// </summary>
public sealed class VideoPipelineStopFinaleRaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// VP-01：呈现循环已通过取消检查、停在主时钟读取上；此时 Stop（取消+关帧队列）再放行，
    /// 呈现循环走到「队空+队列已关闭」分支——不得触发 Completed（用户停止不是自然结束）。
    /// </summary>
    [Fact]
    public async Task Stop_WhilePresentLoopBetweenCancelCheckAndEmptyDrain_DoesNotComplete()
    {
        var clock = new MediaClock();
        var synchronizer = new Synchronizer(clock, TimeSpan.Zero);
        var masterGate = new BlockingMasterClock();
        synchronizer.SetMasterClockProvider(masterGate.Read);

        await using var pipeline = new VideoPipeline(
            Channel.CreateBounded<MediaPacket>(16), new GatedDecoder(), new NoopRenderer(),
            new FrameQueue(), synchronizer, clock, NullLogger<VideoPipeline>.Instance);

        int completed = 0, faulted = 0;
        pipeline.Completed += (_, _) => Interlocked.Increment(ref completed);
        pipeline.Faulted += (_, _) => Interlocked.Increment(ref faulted);

        pipeline.Start();
        pipeline.SignalAudioReady();
        // 呈现循环进入节拍快照块后阻塞在主时钟读取上——该点位于取消检查之后、队空判定之前。
        await WaitUntilAsync(() => masterGate.Entered, timeoutMs: 10000);

        pipeline.Stop();
        masterGate.Release();

        await Task.Delay(300, Ct); // 若误判自然完成，Completed 此刻必已触发
        completed.Should().Be(0, "用户 Stop 关队列造成的「队空+已关闭」不得误判为自然完成");
        faulted.Should().Be(0);
    }

    /// <summary>
    /// VP-02 编排面：时长收尾触发后呈现循环按自然完成收尾（Completed 恰一次）；
    /// 解码循环随后产出帧入队已关闭的帧队列——不得误报 Faulted，帧归还池。
    /// </summary>
    [Fact]
    public async Task FinishAtDuration_DecodeProducesAfterFinale_CompletesWithoutFault()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new GatedDecoder();
        var pool = new CountingPool();

        await using var pipeline = new VideoPipeline(
            packetQueue, decoder, new NoopRenderer(), new FrameQueue(),
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool);

        int completed = 0, faulted = 0;
        pipeline.Completed += (_, _) => Interlocked.Increment(ref completed);
        pipeline.Faulted += (_, _) => Interlocked.Increment(ref faulted);

        pipeline.Start();
        pipeline.SignalAudioReady();
        await WaitUntilAsync(() => decoder.Entered);

        pipeline.FinishAtDuration();
        await WaitUntilAsync(() => Volatile.Read(ref completed) == 1);

        decoder.Release(); // 收尾已关帧队列：解码此刻才产出帧
        await Task.Delay(300, Ct);

        faulted.Should().Be(0, "收尾关闭帧队列后的入队失败是正常退场，不是解码故障");
        pool.ReturnCount.Should().Be(1, "入队失败的帧仍归解码循环，须归还防池壳泄漏");
        completed.Should().Be(1);
    }

    /// <summary>
    /// VP-02 失效面（确定性证伪）：帧队列在解码循环脚下被关闭（取消令牌未取消），
    /// 解码产出入队必抛 ChannelClosedException——不得走故障通道，帧须归还。
    /// </summary>
    [Fact]
    public async Task DecodeLoop_FrameQueueClosedUnderfoot_ReturnsFrameWithoutFault()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new GatedDecoder();
        var pool = new CountingPool();
        var frameQueue = new FrameQueue();

        await using var pipeline = new VideoPipeline(
            packetQueue, decoder, new NoopRenderer(), frameQueue,
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool);

        int faulted = 0;
        pipeline.Faulted += (_, _) => Interlocked.Increment(ref faulted);

        pipeline.Start();
        pipeline.SignalAudioReady();
        await WaitUntilAsync(() => decoder.Entered);

        // 模拟收尾/停止对帧队列的关闭（不取消 CTS）：入队失败只能是 ChannelClosedException。
        frameQueue.Complete();
        decoder.Release();
        await Task.Delay(300, Ct);

        faulted.Should().Be(0, "帧队列被关闭是收尾意图，解码入队失败不得误报 Faulted");
        pool.ReturnCount.Should().Be(1, "入队失败的帧须归还（故障通道不归还即泄漏）");
    }

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(0, new byte[] { 1 }, timestamp, TimeSpan.FromMilliseconds(33), true);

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

    /// <summary>主时钟替身：所有读取阻塞到放行（把呈现循环停在快照块内的确定点）。</summary>
    private sealed class BlockingMasterClock
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _entered;

        public bool Entered => Volatile.Read(ref _entered) == 1;

        public TimeSpan Read()
        {
            Interlocked.Exchange(ref _entered, 1);
            _gate.Wait();
            return TimeSpan.Zero;
        }

        public void Release() => _gate.Set();
    }

    /// <summary>解码门闩替身：首次解码阻塞，释放后产出一帧（构造「入队前」确定点）。</summary>
    private sealed class GatedDecoder : IVideoDecoder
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
        public ValueTask DisposeAsync() { _gate.Dispose(); return ValueTask.CompletedTask; }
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
