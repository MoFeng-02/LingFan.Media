using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="AudioPipeline.SubmitBatch"/> 的时间拉伸展开所有权语义：Process 接管并释放输入帧，
/// 展开中途异常时只归还所有权未移交的原始帧，已产出的拉伸输出必须释放。
/// </summary>
/// <remarks>
/// 所有权错一次不会立刻报错：把已释放的帧再归还会让壳复活入池（后续双释放/串用），
/// 漏释放拉伸输出在引擎产出零拷贝帧时就是原生缓冲泄漏。
/// </remarks>
public sealed class AudioPipelineSubmitBatchTests
{
    private static AudioFrame Frame(int index) => new(
        new byte[960 * 2 * 2], 48000, 2, SampleFormat.S16,
        TimeSpan.FromMilliseconds(index * 20), TimeSpan.FromMilliseconds(20), 960);

    private static (AudioPipeline Pipeline, RecordingPool Pool, IAudioOutput Output) CreatePipeline(
        IAudioTimeStretch? stretch, float speed)
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Speed.Returns(speed);
        IAudioOutput output = Substitute.For<IAudioOutput>();
        var pool = new RecordingPool();
        var pipeline = new AudioPipeline(
            Channel.CreateUnbounded<MediaPacket>(),
            Substitute.For<IAudioDecoder>(),
            output,
            new SampleQueue(),
            new Synchronizer(clock),
            clock,
            NullLogger<AudioPipeline>.Instance,
            pool,
            timeStretch: stretch);
        return (pipeline, pool, output);
    }

    /// <summary>
    /// 展开中途异常：已移交帧由 Process 释放、不得再归还；未移交帧恰归还一次；已产出拉伸输出被释放。
    /// 失败证明把已释放帧重新归池（壳复活）或漏释放拉伸输出。
    /// </summary>
    [Fact]
    public void SubmitBatch_StretchThrowsMidBatch_ReturnsOnlyUnhandedFramesAndDisposesStretched()
    {
        var stretch = new ScriptedStretch(throwOnCall: 2);
        var (pipeline, pool, output) = CreatePipeline(stretch, speed: 2f);
        var batch = new List<AudioFrame> { Frame(0), Frame(1), Frame(2) };

        try
        {
            Action act = () => pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            act.Should().Throw<InvalidOperationException>();
            batch[0].IsDisposed.Should().BeTrue("第一帧已被 Process 接管释放");
            batch[1].IsDisposed.Should().BeTrue("抛异常的那一帧同样由 Process 释放");
            pool.Returned.Should().ContainSingle().Which.Should().BeSameAs(batch[2]);
            batch[2].IsDisposed.Should().BeFalse("未移交帧走池归还而非释放");
            stretch.Outputs.Should().ContainSingle();
            stretch.Outputs[0].IsDisposed.Should().BeTrue("已产出的拉伸输出必须释放");
            output.DidNotReceive().Submit(Arg.Any<AudioFrame>());
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>展开成功：原始帧由 Process 释放，拉伸输出提交后全部释放，无帧归池。</summary>
    [Fact]
    public void SubmitBatch_StretchSucceeds_DisposesOriginalsAndStretchedOutputs()
    {
        var stretch = new ScriptedStretch();
        var (pipeline, pool, output) = CreatePipeline(stretch, speed: 2f);
        var batch = new List<AudioFrame> { Frame(0), Frame(1), Frame(2) };

        try
        {
            pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            output.Received(3).Submit(Arg.Any<AudioFrame>());
            batch.Should().OnlyContain(f => f.IsDisposed);
            stretch.Outputs.Should().HaveCount(3);
            stretch.Outputs.Should().OnlyContain(f => f.IsDisposed);
            pool.Returned.Should().BeEmpty();
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>非拉伸路径：全部原始帧提交后按序归还到池，不释放。</summary>
    [Fact]
    public void SubmitBatch_NoStretch_ReturnsAllFramesToPool()
    {
        var (pipeline, pool, output) = CreatePipeline(stretch: null, speed: 1f);
        var batch = new List<AudioFrame> { Frame(0), Frame(1), Frame(2) };

        try
        {
            pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            output.Received(3).Submit(Arg.Any<AudioFrame>());
            pool.Returned.Should().Equal(batch);
            batch.Should().OnlyContain(f => !f.IsDisposed);
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>输出提交失败（非拉伸）：输出不接管所有权，全部原始帧仍须归还。</summary>
    [Fact]
    public void SubmitBatch_OutputThrows_ReturnsAllFrames()
    {
        var (pipeline, pool, output) = CreatePipeline(stretch: null, speed: 1f);
        output.When(o => o.Submit(Arg.Any<AudioFrame>()))
              .Do(_ => throw new InvalidOperationException("设备故障"));
        var batch = new List<AudioFrame> { Frame(0), Frame(1), Frame(2) };

        try
        {
            Action act = () => pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            act.Should().Throw<InvalidOperationException>();
            pool.Returned.Should().Equal(batch);
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>拉伸引擎替身：接管并释放输入帧；第 throwOnCall 次调用（1 起）抛异常模拟中途失败。</summary>
    private sealed class ScriptedStretch : IAudioTimeStretch
    {
        private readonly int _throwOnCall;
        private int _calls;

        public ScriptedStretch(int throwOnCall = 0) => _throwOnCall = throwOnCall;

        public List<AudioFrame> Outputs { get; } = [];

        public bool IsAvailable => true;

        public double Rate { get; set; }

        public void Configure(int sampleRate, int channels, SampleFormat format) { }

        public IReadOnlyList<AudioFrame> Process(AudioFrame frame)
        {
            _calls++;
            if (_calls == _throwOnCall)
            {
                frame.Dispose(); // 契约：无论成败输入都由 Process 释放
                throw new InvalidOperationException("拉伸引擎故障");
            }

            var output = new AudioFrame(
                new byte[480 * 2 * 2], frame.SampleRate, frame.Channels, frame.SampleFormat,
                frame.Timestamp, frame.Duration, 480);
            Outputs.Add(output);
            frame.Dispose();
            return new[] { output };
        }

        public IReadOnlyList<AudioFrame> Flush() => [];

        public void Reset() { }

        public void Dispose() { }
    }

    /// <summary>记录归还行为的帧池替身。</summary>
    private sealed class RecordingPool : IFramePool<AudioFrame>
    {
        public List<AudioFrame> Returned { get; } = [];

        public AudioFrame Rent() => new();

        public void Return(AudioFrame item) => Returned.Add(item);
    }
}
