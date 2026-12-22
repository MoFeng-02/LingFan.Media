using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 音频采样队列满时的背压锚定：解码后的帧不得因队列容量已满被直接归还丢弃，
/// 须由本循环提交一小量子腾出空间后重试入队并全部提交；背压提交期间不得持有解码锁，
/// 定位复位仍能及时完成解码器复位而不走延迟重置路径。
/// </summary>
public sealed class AudioPipelineBackpressureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(0, new byte[] { 1 }, timestamp, TimeSpan.FromMilliseconds(20), true);

    /// <summary>
    /// 容量 1 使前瞻解码第二帧时采样队列已满：旧实现直接归还解码帧（丢帧），
    /// 修复后须提交首帧腾位、重试入队，六帧全部按序提交且各归还一次。
    /// </summary>
    [Fact]
    public async Task SampleQueueFull_DecodedFramesAreSubmittedNotDropped()
    {
        const int frameCount = 6;
        var packetQueue = Channel.CreateUnbounded<MediaPacket>();
        for (int i = 0; i < frameCount; i++)
            packetQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(i * 20)));

        var decoder = new SequenceDecoder();
        var pool = new RecordingPool();
        var sampleQueue = new SampleQueue(capacity: 1, maxDuration: TimeSpan.FromHours(1), maxBytes: long.MaxValue);
        var clock = new MediaClock();
        var output = Substitute.For<IAudioOutput>();
        var submitted = new List<TimeSpan>();
        output.When(o => o.Submit(Arg.Any<AudioFrame>())).Do(ci =>
        {
            lock (submitted)
                submitted.Add(ci.Arg<AudioFrame>().Timestamp);
        });

        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var pipeline = new AudioPipeline(
            packetQueue, decoder, output, sampleQueue,
            new Synchronizer(clock), clock, NullLogger<AudioPipeline>.Instance, pool);
        pipeline.Completed += (_, _) => completed.TrySetResult();
        pipeline.Faulted += (_, ex) => completed.TrySetException(ex);

        await pipeline.StartAsync(TestContext.Current.CancellationToken);
        packetQueue.Writer.TryComplete();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        submitted.Should().Equal(
            Enumerable.Range(0, frameCount).Select(i => TimeSpan.FromMilliseconds(i * 20)),
            "队列满时不得丢帧：应提交腾出空间后重试入队并按序全部提交");
        pool.Returned.Should().HaveCount(frameCount, "每个解码帧都须归还一次（提交后归还），不得重复归还或泄漏");
    }

    /// <summary>
    /// 队列满时的背压提交阻塞在输出 Submit 上：此时解码锁必须已释放，
    /// 定位复位在循环停止等待（有界超时）后立刻拿到解码锁并执行解码器 Reset。
    /// 失败证明入队仍持解码锁，复位会等满 2s 锁超时并改走延迟 Reset 路径。
    /// </summary>
    [Fact]
    public async Task QueueFull_BackpressureSubmit_DoesNotHoldDecodeLockDuringSeekReset()
    {
        var packetQueue = Channel.CreateUnbounded<MediaPacket>();
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        packetQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(20)));
        var decoder = new SequenceDecoder();
        var pool = new RecordingPool();
        var sampleQueue = new SampleQueue(capacity: 1, maxDuration: TimeSpan.FromHours(1), maxBytes: long.MaxValue);
        var clock = new MediaClock();

        var submitEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var submitGate = new ManualResetEventSlim(false);
        var output = Substitute.For<IAudioOutput>();
        output.When(o => o.Submit(Arg.Any<AudioFrame>())).Do(_ =>
        {
            submitEntered.TrySetResult();
            submitGate.Wait(TimeSpan.FromSeconds(10));
        });

        await using var pipeline = new AudioPipeline(
            packetQueue, decoder, output, sampleQueue,
            new Synchronizer(clock), clock, NullLogger<AudioPipeline>.Instance, pool);

        await pipeline.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            // 首帧入队后前瞻解码第二帧：队列满 → 背压提交首帧并阻塞在输出 Submit 上。
            await submitEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

            var reset = pipeline.ResetForSeekAsync();
            await WaitUntilAsync(() => decoder.ResetCount == 1, timeoutMs: 4000);

            decoder.ResetCount.Should().Be(1, "背压提交期间解码锁已释放，复位应立即复位解码器而非延迟重置");
            submitGate.Set();
            await reset.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        finally
        {
            submitGate.Set();
        }

        decoder.ResetCount.Should().Be(1);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"条件在 {timeoutMs}ms 内未满足");
            await Task.Delay(10, Ct);
        }
    }

    /// <summary>顺序解码替身：每次解码返回一帧，时间戳为 20ms × 调用序号。</summary>
    private sealed class SequenceDecoder : IAudioDecoder
    {
        private int _calls;
        private int _resetCount;

        public int ResetCount => Volatile.Read(ref _resetCount);

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(AudioCodec codec, AudioSettings settings) { }
        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
        {
            int call = Interlocked.Increment(ref _calls) - 1;
            var frame = new AudioFrame(
                new byte[960 * 2 * 2], 48000, 2, SampleFormat.S16,
                TimeSpan.FromMilliseconds(call * 20), TimeSpan.FromMilliseconds(20), 960);
            return ValueTask.FromResult<AudioFrame?>(frame);
        }
        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() => Interlocked.Increment(ref _resetCount);
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() { }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>记录归还并释放的帧池替身（归还即释放，验证泄漏对账）。</summary>
    private sealed class RecordingPool : IFramePool<AudioFrame>
    {
        private readonly List<TimeSpan> _returned = [];

        public IReadOnlyList<TimeSpan> Returned
        {
            get { lock (_returned) return _returned.ToList(); }
        }

        public AudioFrame Rent() => new();
        public void Return(AudioFrame frame)
        {
            lock (_returned) _returned.Add(frame.Timestamp);
            frame.Dispose();
        }
    }
}
