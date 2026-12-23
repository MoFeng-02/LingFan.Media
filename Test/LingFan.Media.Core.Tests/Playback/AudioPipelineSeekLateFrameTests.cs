using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 音频管线定位复位的迟到帧/抽干窗口锚定：原生解码不可取消，复位完成后旧解码才返回的帧
/// 不得写入新一轮采样队列；旧循环取消清队不得抽干已属新一轮的采样（复位自身会清队）。
/// 窗口用门闩解码替身确定性构造：旧解码钉在返回前，复位完整落定后再放行。
/// </summary>
public sealed class AudioPipelineSeekLateFrameTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 旧解码在复位完成后才返回：迟到帧须归还帧池，不得入队新一轮采样队列。
    /// 失败证明把旧位置的声音写进新位置（串音）。
    /// </summary>
    [Fact]
    public async Task SeekReset_DecodeReturnsLate_ReturnsFrameInsteadOfInjectingNewRun()
    {
        var packetQueue = Channel.CreateUnbounded<MediaPacket>();
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new TwoStageDecoder();
        var pool = new TimestampPool();
        var sampleQueue = new SampleQueue();
        var clock = new MediaClock();

        await using var pipeline = new AudioPipeline(
            packetQueue, decoder, Substitute.For<IAudioOutput>(), sampleQueue,
            new Synchronizer(clock), clock, NullLogger<AudioPipeline>.Instance, pool);

        await pipeline.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => decoder.Entered1);

        // 旧解码钉在 DecodeAsync 内（持解码锁）：循环停止等待与解码锁等待均超时，
        // 复位走强清队列 + 延迟 Reset 路径后返回。
        await pipeline.ResetForSeekAsync();

        packetQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(20)));
        await pipeline.ResumeAfterSeekAsync();

        // 放行旧解码：此刻新一轮令牌已生效。新解码须等旧循环释放解码锁后才进入（门闩2钉住）。
        decoder.ReleaseGate1();
        await WaitUntilAsync(() => decoder.Entered2 && pool.Returned.Contains(TimeSpan.Zero));
        pipeline.Pause();
        await Task.Delay(300, Ct);

        sampleQueue.Count.Should().Be(0, "旧轮迟到帧不得写入新一轮采样队列");
        pool.Returned.Should().ContainSingle().Which.Should().Be(TimeSpan.Zero, "迟到帧须归还帧池防壳泄漏");

        decoder.ReleaseGate2();
    }

    /// <summary>
    /// 旧循环在取消清队分支遇到已属新一轮的采样：不得抽干（复位自身会清队，新采样归新一轮）。
    /// 失败证明旧循环把新一轮已解码的采样归还掉（新位置起播无声/欠载）。
    /// </summary>
    [Fact]
    public async Task SeekReset_OldLoopCancelDrain_DoesNotDrainNewRunSamples()
    {
        var packetQueue = Channel.CreateUnbounded<MediaPacket>();
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        packetQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(20)));
        var decoder = new ThreeStageDecoder();
        var pool = new TimestampPool();
        var sampleQueue = new SampleQueue();
        var clock = new MediaClock();

        await using var pipeline = new AudioPipeline(
            packetQueue, decoder, Substitute.For<IAudioOutput>(), sampleQueue,
            new Synchronizer(clock), clock, NullLogger<AudioPipeline>.Instance, pool);

        await pipeline.StartAsync(TestContext.Current.CancellationToken);
        // 首帧直出入队；前瞻取第二包钉在门闩旧（持解码锁），首帧留在采样队列。
        await WaitUntilAsync(() => decoder.EnteredOld);

        await pipeline.ResetForSeekAsync(); // 锁超时强清：首帧由复位归池

        packetQueue.Writer.TryWrite(Packet(TimeSpan.FromMilliseconds(60)));
        await pipeline.ResumeAfterSeekAsync();
        // 等新循环取走第三包并阻塞在解码锁上（旧循环仍持锁钉在门闩旧），
        // 此后新循环在门闩新放行前不会再碰采样队列。
        await WaitUntilAsync(() => packetQueue.Reader.Count == 0);
        await Task.Delay(50, Ct);

        // 模拟新一轮已解码入队的采样（测试持有队列实例；新解码钉在门闩新，尚未产出）。
        var newRunSample = Frame(TimeSpan.FromMilliseconds(40));
        sampleQueue.TryEnqueue(newRunSample).Should().BeTrue();

        // 放行旧解码：迟到帧归还后，旧循环前瞻走到取消清队分支——队列里已是新轮采样。
        decoder.ReleaseGateOld();
        await WaitUntilAsync(() => decoder.EnteredNew && pool.Returned.Contains(TimeSpan.FromMilliseconds(20)));
        await Task.Delay(300, Ct);

        sampleQueue.Count.Should().Be(1, "旧循环取消清队不得抽干新一轮采样");
        sampleQueue.Peek().Should().BeSameAs(newRunSample);
        pool.Returned.Should().NotContain(TimeSpan.FromMilliseconds(40), "新轮采样不得被旧循环归还");
        pool.Returned.Should().Contain(TimeSpan.Zero, "复位强清归还首帧");
        pool.Returned.Should().Contain(TimeSpan.FromMilliseconds(20), "旧轮迟到帧归还");

        decoder.ReleaseGateNew();
    }

    private static MediaPacket Packet(TimeSpan timestamp) =>
        new(0, new byte[] { 1 }, timestamp, TimeSpan.FromMilliseconds(20), true);

    private static AudioFrame Frame(TimeSpan timestamp) =>
        new(new byte[960 * 2 * 2], 48000, 2, SampleFormat.S16,
            timestamp, TimeSpan.FromMilliseconds(20), 960);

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
    private sealed class TwoStageDecoder : IAudioDecoder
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
        public void Initialize(AudioCodec codec, AudioSettings settings) { }
        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
        {
            int call = Interlocked.Increment(ref _calls);
            if (call == 1)
            {
                Interlocked.Exchange(ref _entered1, 1);
                _gate1.Wait();
                return ValueTask.FromResult<AudioFrame?>(Frame(TimeSpan.Zero));
            }
            Interlocked.Exchange(ref _entered2, 1);
            _gate2.Wait();
            return ValueTask.FromResult<AudioFrame?>(Frame(TimeSpan.FromMilliseconds(20)));
        }
        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() { }
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() { _gate1.Dispose(); _gate2.Dispose(); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>三级门闩解码替身：首帧直出；第二包钉在门闩旧（旧轮前瞻）；第三包钉在门闩新（新轮）。</summary>
    private sealed class ThreeStageDecoder : IAudioDecoder
    {
        private readonly ManualResetEventSlim _gateOld = new(false);
        private readonly ManualResetEventSlim _gateNew = new(false);
        private int _calls;
        private int _enteredOld;
        private int _enteredNew;

        public bool EnteredOld => Volatile.Read(ref _enteredOld) == 1;
        public bool EnteredNew => Volatile.Read(ref _enteredNew) == 1;
        public void ReleaseGateOld() => _gateOld.Set();
        public void ReleaseGateNew() => _gateNew.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(AudioCodec codec, AudioSettings settings) { }
        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
        {
            int call = Interlocked.Increment(ref _calls);
            if (call == 1)
                return ValueTask.FromResult<AudioFrame?>(Frame(TimeSpan.Zero));
            if (call == 2)
            {
                Interlocked.Exchange(ref _enteredOld, 1);
                _gateOld.Wait();
                return ValueTask.FromResult<AudioFrame?>(Frame(TimeSpan.FromMilliseconds(20)));
            }
            Interlocked.Exchange(ref _enteredNew, 1);
            _gateNew.Wait();
            return ValueTask.FromResult<AudioFrame?>(Frame(TimeSpan.FromMilliseconds(60)));
        }
        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() { }
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() { _gateOld.Dispose(); _gateNew.Dispose(); }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>按时间戳记录归还的帧池替身（归还即释放，验证泄漏对账）。</summary>
    private sealed class TimestampPool : IFramePool<AudioFrame>
    {
        private readonly List<TimeSpan> _returned = [];
        public IReadOnlyList<TimeSpan> Returned { get { lock (_returned) return _returned.ToList(); } }

        public AudioFrame Rent() => new();
        public void Return(AudioFrame frame)
        {
            lock (_returned) _returned.Add(frame.Timestamp);
            frame.Dispose();
        }
    }
}
