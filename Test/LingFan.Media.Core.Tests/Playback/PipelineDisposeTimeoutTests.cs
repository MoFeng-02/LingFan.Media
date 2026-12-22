using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>
/// 管线释放的 join 超时窗口锚定：解码钉死在不可取消的原生调用内超过 join 超时时，
/// 释放不得与在途操作竞态（解码锁/CTS 有意保留），收尾期异常不得经 Faulted 污染播放器状态。
/// 失败证明超时后仍释放解码锁——在途 Release 命中已释放信号量，故障误报为播放故障。
/// </summary>
public sealed class PipelineDisposeTimeoutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// 视频：解码持锁钉死超 join 超时后 Dispose，放行解码不得触发 Faulted，帧须归还。
    /// </summary>
    [Fact]
    public async Task VideoDispose_DecodeStuckPastJoinTimeout_NoFaultOnLateRelease()
    {
        var packetQueue = Channel.CreateBounded<MediaPacket>(16);
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new GatedVideoDecoder();
        var pool = new CountingVideoPool();

        var pipeline = new VideoPipeline(
            packetQueue, decoder, new NoopRenderer(), new FrameQueue(),
            new Synchronizer(new MediaClock(), TimeSpan.Zero), new MediaClock(),
            NullLogger<VideoPipeline>.Instance, pool);

        int faulted = 0;
        pipeline.Faulted += (_, _) => Interlocked.Increment(ref faulted);

        pipeline.Start();
        pipeline.SignalAudioReady();
        await WaitUntilAsync(() => decoder.Entered);

        // 解码钉死在 DecodeAsync（持解码锁）：join 5s 必超时。
        pipeline.Dispose();

        decoder.Release(); // 在途解码此刻才返回：锁若已被释放，Release 即竞态
        await Task.Delay(500, Ct);

        faulted.Should().Be(0, "释放收尾期的在途异常不得误报为播放故障");
        pool.ReturnCount.Should().Be(1, "迟到帧仍须归还防池壳泄漏");
    }

    /// <summary>
    /// 音频：解码持锁钉死超 join 超时后 Dispose，放行解码不得触发 Faulted，帧须归还。
    /// </summary>
    [Fact]
    public async Task AudioDispose_DecodeStuckPastJoinTimeout_NoFaultOnLateRelease()
    {
        var packetQueue = Channel.CreateUnbounded<MediaPacket>();
        packetQueue.Writer.TryWrite(Packet(TimeSpan.Zero));
        var decoder = new GatedAudioDecoder();
        var pool = new CountingAudioPool();
        var clock = new MediaClock();

        var pipeline = new AudioPipeline(
            packetQueue, decoder, Substitute.For<IAudioOutput>(), new SampleQueue(),
            new Synchronizer(clock), clock, NullLogger<AudioPipeline>.Instance, pool);

        int faulted = 0;
        pipeline.Faulted += (_, _) => Interlocked.Increment(ref faulted);

        await pipeline.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => decoder.Entered);

        pipeline.Dispose();

        decoder.Release();
        await Task.Delay(500, Ct);

        faulted.Should().Be(0, "释放收尾期的在途异常不得误报为播放故障");
        pool.ReturnCount.Should().Be(1, "迟到帧仍须归还防池壳泄漏");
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

    /// <summary>门闩视频解码替身：解码钉在门闩上（模拟不可取消的原生解码），放行后产出一帧。</summary>
    private sealed class GatedVideoDecoder : IVideoDecoder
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
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    /// <summary>门闩音频解码替身：同视频侧口径。</summary>
    private sealed class GatedAudioDecoder : IAudioDecoder
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _entered;

        public bool Entered => Volatile.Read(ref _entered) == 1;
        public void Release() => _gate.Set();

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public void Initialize(AudioCodec codec, AudioSettings settings) { }
        public ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet)
        {
            Interlocked.Exchange(ref _entered, 1);
            _gate.Wait();
            return ValueTask.FromResult<AudioFrame?>(new AudioFrame(
                new byte[960 * 2 * 2], 48000, 2, SampleFormat.S16,
                packet.Timestamp, TimeSpan.FromMilliseconds(20), 960));
        }
        public ValueTask<AudioFrame?> FlushAsync() => ValueTask.FromResult<AudioFrame?>(null);
        public void Reset() { }
        public AudioCodec Codec => AudioCodec.AAC;
        public int OutputSampleRate => 48000;
        public int OutputChannels => 2;
        public void Dispose() => _gate.Dispose();
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    private sealed class CountingVideoPool : IFramePool<VideoFrame>
    {
        private int _returnCount;
        public int ReturnCount => Volatile.Read(ref _returnCount);
        public VideoFrame Rent() => throw new NotSupportedException("本替身只观测归还。");
        public void Return(VideoFrame frame) { Interlocked.Increment(ref _returnCount); frame.Dispose(); }
    }

    private sealed class CountingAudioPool : IFramePool<AudioFrame>
    {
        private int _returnCount;
        public int ReturnCount => Volatile.Read(ref _returnCount);
        public AudioFrame Rent() => new();
        public void Return(AudioFrame frame) { Interlocked.Increment(ref _returnCount); frame.Dispose(); }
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
