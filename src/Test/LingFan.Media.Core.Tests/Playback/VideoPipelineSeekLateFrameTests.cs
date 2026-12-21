using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 定位复位的迟到帧窗口锚定：原生解码不可取消，复位（含解码锁超时强清路径）完成后
/// 旧解码才返回的帧不得写入新一轮帧队列，旧轮 EOS 排空不得关闭新一轮的帧队列。
/// 窗口用门闩解码替身确定性构造：旧解码/排空钉在返回前，复位完整落定后再放行。
/// </summary>
public sealed class VideoPipelineSeekLateFrameTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 旧解码在复位完成后才返回：迟到帧须归还帧池，不得入队新一轮，也不得被新一轮呈现。
    /// 失败证明把迟到帧写进复位后的帧队列（旧画面串入新位置）。
    /// </summary>
    [Fact]
    public async Task SeekReset_DecodeReturnsLate_ReturnsFrameInsteadOfInjectingNewRun()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        // 迟到帧用远未来 PTS：若被误入队，同步器判「早到」驻留队列（不丢不呈），
        // 使「入队与否」可被 Count 直接观测；PTS=0 的帧会被判迟到丢弃而抹掉注入痕迹。
        var latePts = TimeSpan.FromHours(1);
        packetQueue.Writer.TryWrite(Packet(latePts));
        var decoder = new TwoStageDecoder();
        var pool = new TimestampPool();
        var renderer = new RecordingRenderer();
        var frameQueue = new FrameQueue();

        await using var pipeline = new VideoPipeline(
            packetQueue, decoder, renderer, frameQueue,
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool,
            videoFrameSink: frame => renderer.Present(frame));

        pipeline.Start();
        pipeline.SignalAudioReady();
        await WaitUntilAsync(() => decoder.Entered1);

        // 旧解码钉在 DecodeAsync 内（持解码锁）：循环停止等待与解码锁等待均超时，
        // 复位走强清队列 + 延迟 Reset 路径后返回。
        await pipeline.ResetForSeekAsync();

        packetQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(200)));
        pipeline.ResumeAfterSeek();

        // 放行旧解码：此刻新一轮令牌已生效。新解码须等旧循环释放解码锁后才进入（门闩2钉住）。
        decoder.ReleaseGate1();
        await WaitUntilAsync(() => decoder.Entered2 && pool.Returned.Contains(latePts));
        pipeline.Pause();
        await Task.Delay(300, Ct);

        frameQueue.Count.Should().Be(0, "旧轮迟到帧不得写入新一轮帧队列");
        renderer.Presented.Should().BeEmpty("新一轮不得呈现旧轮迟到帧");
        pool.Returned.Should().ContainSingle().Which.Should().Be(latePts, "迟到帧须归还帧池防壳泄漏");

        decoder.ReleaseGate2();
    }

    /// <summary>
    /// 旧轮 EOS 排空在复位完成后才返回：迟到排空帧须归还，且不得 Complete 新一轮的帧队列
    /// （否则新呈现循环把「队空 + 已关闭」误判为流末而提前收尾）。
    /// </summary>
    [Fact]
    public async Task SeekReset_EosDrainReturnsLate_DoesNotCompleteNewRunQueue()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new EosDrainDecoder();
        var pool = new TimestampPool();
        var renderer = new RecordingRenderer();
        var frameQueue = new FrameQueue();

        await using var pipeline = new VideoPipeline(
            packetQueue, decoder, renderer, frameQueue,
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool,
            videoFrameSink: frame => renderer.Present(frame));

        pipeline.Start();
        pipeline.SignalAudioReady();
        // 首帧解码完成后关闭包通道：解码循环读到通道关闭进入 EOS 排空，钉在 FlushAsync 内。
        // 用解码完成标志而非队列计数观测——首帧可能随即被呈现循环取走，计数窗口在并发负载下不可靠。
        await WaitUntilAsync(() => decoder.FirstDecodeDone);
        packetQueue.Writer.Complete();
        await WaitUntilAsync(() => decoder.FlushEntered);

        // 排空不持解码锁：复位等循环退出超时后直接在锁内清队列（首帧归池）并复位解码器。
        await pipeline.ResetForSeekAsync();

        // 重播语义：包通道重建后重指向（与 BufferManager.ResetQueues + SetPacketQueue 同构）。
        var newPacketQueue = Channel.CreateBounded<MediaPacket>(16);
        newPacketQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(200)));
        pipeline.SetPacketQueue(newPacketQueue);
        pipeline.ResumeAfterSeek();
        await WaitUntilAsync(() => decoder.Entered2);
        pipeline.Pause();

        decoder.ReleaseFlushGate(); // 旧轮排空此刻才返回迟到帧
        await WaitUntilAsync(() => pool.Returned.Contains(TimeSpan.FromMilliseconds(500)));
        await Task.Delay(300, Ct);

        frameQueue.Count.Should().Be(0, "旧轮迟到排空帧不得写入新一轮帧队列");
        frameQueue.IsCompleted.Should().BeFalse("旧轮排空不得关闭新一轮的帧队列");
        renderer.Presented.Should().OnlyContain(p => p == TimeSpan.Zero,
            "只允许首轮合法呈现的首帧；迟到排空帧与新轮门闩帧不得上屏");
        // 复位清队归还首帧、迟到排空帧归还各恰一次（按发生顺序）。
        pool.Returned.Should().Equal(TimeSpan.Zero, TimeSpan.FromMilliseconds(500));

        decoder.ReleaseGate2();
    }

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(0, new byte[] { 1 }, timestamp, TimeSpan.FromMilliseconds(33), true);

    private static VideoFrame Frame(TimeSpan timestamp) =>
        new(2, 2, PixelFormat.BGRA32,
            new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
            timestamp, TimeSpan.FromMilliseconds(33), true);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"条件在 {timeoutMs}ms 内未满足");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>两级门闩解码替身：第 1 次解码钉在门闩1（旧轮），第 2 次钉在门闩2（新轮）。</summary>
    private sealed class TwoStageDecoder : IVideoDecoder
    {
        private readonly ManualResetEventSlim _gate1 = new(false);
        private readonly ManualResetEventSlim _gate2 = new(false);
        private int _calls;
        private int _entered1;
        private int _entered2;

        public bool Entered1 => Volatile.Read(ref _entered1) == 1;
        public bool Entered2 => Volatile.Read(ref _entered2) == 1;
        public void ReleaseGate1() => _gate1.Set();
        public void ReleaseGate2() => _gate2.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            int call = Interlocked.Increment(ref _calls);
            if (call == 1)
            {
                Interlocked.Exchange(ref _entered1, 1);
                _gate1.Wait();
                return ValueTask.FromResult<VideoFrame?>(Frame(TimeSpan.FromHours(1)));
            }
            Interlocked.Exchange(ref _entered2, 1);
            _gate2.Wait();
            return ValueTask.FromResult<VideoFrame?>(Frame(TimeSpan.FromMilliseconds(200)));
        }
        public ValueTask<VideoFrame?> FlushAsync() => ValueTask.FromResult<VideoFrame?>(null);
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { _gate1.Dispose(); _gate2.Dispose(); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>EOS 排空门闩替身：首帧直出；FlushAsync 首次钉在门闩后返回迟到帧，其后取尽。</summary>
    private sealed class EosDrainDecoder : IVideoDecoder
    {
        private readonly ManualResetEventSlim _flushGate = new(false);
        private readonly ManualResetEventSlim _gate2 = new(false);
        private int _calls;
        private int _flushCalls;
        private int _flushEntered;
        private int _entered2;
        private int _firstDecodeDone;

        public bool FirstDecodeDone => Volatile.Read(ref _firstDecodeDone) == 1;
        public bool FlushEntered => Volatile.Read(ref _flushEntered) == 1;
        public bool Entered2 => Volatile.Read(ref _entered2) == 1;
        public void ReleaseFlushGate() => _flushGate.Set();
        public void ReleaseGate2() => _gate2.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(VideoCodec codec, VideoSettings settings) { }
        public ValueTask<VideoFrame?> DecodeAsync(MediaPacket packet)
        {
            int call = Interlocked.Increment(ref _calls);
            if (call == 1)
            {
                Interlocked.Exchange(ref _firstDecodeDone, 1);
                return ValueTask.FromResult<VideoFrame?>(Frame(TimeSpan.Zero));
            }
            Interlocked.Exchange(ref _entered2, 1);
            _gate2.Wait();
            return ValueTask.FromResult<VideoFrame?>(Frame(TimeSpan.FromMilliseconds(200)));
        }
        public ValueTask<VideoFrame?> FlushAsync()
        {
            if (Interlocked.Increment(ref _flushCalls) == 1)
            {
                Interlocked.Exchange(ref _flushEntered, 1);
                _flushGate.Wait();
                return ValueTask.FromResult<VideoFrame?>(Frame(TimeSpan.FromMilliseconds(500)));
            }
            return ValueTask.FromResult<VideoFrame?>(null);
        }
        public void Reset() { }
        public VideoCodec Codec => VideoCodec.H264;
        public bool IsHardwareAccelerated => false;
        public void Dispose() { _flushGate.Dispose(); _gate2.Dispose(); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>按时间戳记录归还的帧池替身（归还即释放，验证泄漏对账）。</summary>
    private sealed class TimestampPool : IFramePool<VideoFrame>
    {
        private readonly List<TimeSpan> _returned = [];
        public IReadOnlyList<TimeSpan> Returned { get { lock (_returned) return _returned.ToList(); } }

        public VideoFrame Rent() => throw new NotSupportedException("本替身只观测归还。");
        public void Return(VideoFrame frame)
        {
            lock (_returned) _returned.Add(frame.Timestamp);
            frame.Dispose();
        }
    }

    /// <summary>记录呈现帧时间戳的渲染替身（验证旧轮帧是否串入新轮呈现）。</summary>
    private sealed class RecordingRenderer : IVideoRenderer
    {
        private readonly List<TimeSpan> _presented = [];
        public IReadOnlyList<TimeSpan> Presented { get { lock (_presented) return _presented.ToList(); } }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Attach(IRenderTarget target) { }
        public void Detach() { }
        public void Present(VideoFrame frame) { lock (_presented) _presented.Add(frame.Timestamp); }
        public void Clear() { }
        public TimeSpan PresentationLatency => TimeSpan.Zero;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
