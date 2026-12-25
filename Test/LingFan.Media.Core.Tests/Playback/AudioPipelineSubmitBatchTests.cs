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
        clock.Speed = speed;
        IAudioOutput output = Substitute.For<IAudioOutput>();
        var pool = new RecordingPool();
        return CreatePipeline(stretch, clock, output, pool);
    }

    private static (AudioPipeline Pipeline, RecordingPool Pool, IAudioOutput Output) CreatePipeline(
        IAudioTimeStretch? stretch, IMediaClock clock, IAudioOutput output, RecordingPool pool)
    {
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
            stretch.ReanchorCalls.Should().Be(1, "首次进入拉伸态时按首帧输入时间戳锚定");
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

    /// <summary>变换异常：失败帧由变换释放，后续未处理帧各归还一次，不能漏掉当前帧。</summary>
    [Fact]
    public void SubmitBatch_TransformThrows_ReturnsCurrentAndRemainingFramesOnce()
    {
        var pool = new RecordingPool();
        var output = Substitute.For<IAudioOutput>();
        var throwing = new ThrowingTransform(throwOnCall: 2);
        var pipeline = new AudioPipeline(
            Channel.CreateUnbounded<MediaPacket>(),
            Substitute.For<IAudioDecoder>(),
            output,
            new SampleQueue(),
            new Synchronizer(Substitute.For<IMediaClock>()),
            Substitute.For<IMediaClock>(),
            NullLogger<AudioPipeline>.Instance,
            pool,
            transforms: [frame => throwing.Process(frame)]);
        var batch = new List<AudioFrame> { Frame(0), Frame(1), Frame(2) };

        try
        {
            Action act = () => pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            act.Should().Throw<InvalidOperationException>();
            batch[0].IsDisposed.Should().BeTrue("成功的变换按所有权转移释放输入帧");
            batch[1].IsDisposed.Should().BeTrue("失败变换必须释放失败帧");
            batch[2].IsDisposed.Should().BeFalse("后续帧未处理，应归还而不释放");
            pool.Returned.Should().HaveCount(2);
            pool.Returned.Should().Contain(throwing.Outputs[0], "第一帧变换结果仍由管线归还");
            pool.Returned.Should().Contain(batch[2]);
            output.DidNotReceive().Submit(Arg.Any<AudioFrame>());
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>两级替换型串联变换均释放输入并产出新帧：中间帧与原始帧不得入池或提交，仅终态帧提交并归还一次。</summary>
    [Fact]
    public void SubmitBatch_TwoReplacingTransforms_DoesNotReturnDisposedIntermediate()
    {
        var pool = new RecordingPool();
        var output = Substitute.For<IAudioOutput>();
        var intermediates = new List<AudioFrame>();
        var finals = new List<AudioFrame>();
        Func<AudioFrame, AudioFrame> t1 = f =>
        {
            var next = Frame(10 + intermediates.Count);
            f.Dispose();
            intermediates.Add(next);
            return next;
        };
        Func<AudioFrame, AudioFrame> t2 = f =>
        {
            var next = Frame(20 + finals.Count);
            f.Dispose();
            finals.Add(next);
            return next;
        };
        var pipeline = new AudioPipeline(
            Channel.CreateUnbounded<MediaPacket>(),
            Substitute.For<IAudioDecoder>(),
            output,
            new SampleQueue(),
            new Synchronizer(Substitute.For<IMediaClock>()),
            Substitute.For<IMediaClock>(),
            NullLogger<AudioPipeline>.Instance,
            pool,
            transforms: [t1, t2]);
        var batch = new List<AudioFrame> { Frame(0), Frame(1) };

        try
        {
            pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            batch.Should().OnlyContain(f => f.IsDisposed, "原始输入帧由第一级变换释放");
            intermediates.Should().OnlyContain(f => f.IsDisposed, "中间帧由第二级变换释放");
            intermediates.Should().NotContain(f => pool.Returned.Contains(f), "已释放中间帧不得重复归还入池");
            pool.Returned.Should().Equal(finals);
            pool.Returned.Should().OnlyContain(f => !f.IsDisposed);
            output.Received(2).Submit(Arg.Any<AudioFrame>());
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>第二级变换丢弃帧（释放输入并返回 null）：已释放中间帧不得入池、提交或进入拉伸。</summary>
    [Fact]
    public void SubmitBatch_SecondTransformDropsFrame_DoesNotResurrectIntermediate()
    {
        var pool = new RecordingPool();
        var output = Substitute.For<IAudioOutput>();
        var intermediates = new List<AudioFrame>();
        Func<AudioFrame, AudioFrame> t1 = f =>
        {
            var next = Frame(10);
            f.Dispose();
            intermediates.Add(next);
            return next;
        };
        Func<AudioFrame, AudioFrame> drop = f =>
        {
            f.Dispose();
            return null!;
        };
        var pipeline = new AudioPipeline(
            Channel.CreateUnbounded<MediaPacket>(),
            Substitute.For<IAudioDecoder>(),
            output,
            new SampleQueue(),
            new Synchronizer(Substitute.For<IMediaClock>()),
            Substitute.For<IMediaClock>(),
            NullLogger<AudioPipeline>.Instance,
            pool,
            transforms: [t1, drop]);
        var batch = new List<AudioFrame> { Frame(0), Frame(1) };

        try
        {
            pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken);

            batch.Should().OnlyContain(f => f.IsDisposed);
            intermediates.Should().HaveCount(2).And.OnlyContain(f => f.IsDisposed);
            pool.Returned.Should().BeEmpty("被丢弃的中间帧已由变换释放，不得二次归池");
            output.DidNotReceive().Submit(Arg.Any<AudioFrame>());
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>拉伸在途时输出零帧：主钟与观察者不得按原始输入提前推进。</summary>
    [Fact]
    public void SubmitBatch_StretchBuffersInput_DoesNotAdvanceClockOrNotifyObserver()
    {
        var stretch = new ScriptedStretch { ProduceOutput = false };
        var (pipeline, pool, output) = CreatePipeline(stretch, speed: 2f);
        var observed = 0;
        var batch = new List<AudioFrame> { Frame(0) };

        try
        {
            pipeline.SubmitBatch(batch, TestContext.Current.CancellationToken, _ => observed++);

            output.DidNotReceive().Submit(Arg.Any<AudioFrame>());
            observed.Should().Be(0, "没有实际输出 PCM 时不得向音频观察者交付原始帧");
            batch.Should().OnlyContain(f => f.IsDisposed, "输入所有权已移交拉伸引擎");
            pool.Returned.Should().BeEmpty();
        }
        finally
        {
            pipeline.Dispose();
        }
    }

    /// <summary>从非 1x 回到 1x 时，旧尾帧必须先交付，原速输入随后交付。</summary>
    [Fact]
    public void SubmitBatch_RateReturnsToUnity_FlushesOldTailBeforeOriginal()
    {
        var stretch = new ScriptedStretch();
        var clock = Substitute.For<IMediaClock>();
        clock.Speed = 2f;
        var output = Substitute.For<IAudioOutput>();
        var pool = new RecordingPool();
        var (pipeline, _, _) = CreatePipeline(stretch, clock, output, pool);
        pipeline.SubmitBatch([Frame(0)], TestContext.Current.CancellationToken);
        output.ClearReceivedCalls();
        var original = Frame(1);
        clock.Speed = 1f;
        var tail = Frame(2);

        try
        {
            stretch.Tail = [tail];
            pipeline.SubmitBatch([original], TestContext.Current.CancellationToken);

            output.Received(2).Submit(Arg.Any<AudioFrame>());
            tail.IsDisposed.Should().BeTrue("旧倍速尾帧必须释放");
            pool.Returned.Should().ContainSingle().Which.Should().BeSameAs(original);
            stretch.FlushCount.Should().Be(2, "启用和回到原速各冲刷一次");
            stretch.ResetCount.Should().Be(1);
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

        public bool ProduceOutput { get; set; } = true;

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
            frame.Dispose();
            if (!ProduceOutput)
                return [];
            Outputs.Add(output);
            return new[] { output };
        }

        public int ReanchorCalls { get; private set; }

        public IReadOnlyList<AudioFrame> Tail { get; set; } = [];

        public int FlushCount { get; private set; }
        public int ResetCount { get; private set; }

        public IReadOnlyList<AudioFrame> Flush()
        {
            FlushCount++;
            var tail = Tail;
            Tail = [];
            return tail;
        }

        public void Reanchor(TimeSpan inputTimestamp)
        {
            ReanchorCalls++;
        }

        public void Reset() => ResetCount++;

        public void Dispose() { }
    }

    /// <summary>变换替身：成功时释放输入并返回新帧；指定调用抛异常时同样先释放输入。</summary>
    private sealed class ThrowingTransform(int throwOnCall)
    {
        private int _calls;

        public List<AudioFrame> Outputs { get; } = [];

        public AudioFrame Process(AudioFrame frame)
        {
            _calls++;
            frame.Dispose();
            if (_calls == throwOnCall)
                throw new InvalidOperationException("变换故障");
            var output = new AudioFrame(
                new byte[960 * 2 * 2], frame.SampleRate, frame.Channels, frame.SampleFormat,
                frame.Timestamp, frame.Duration, frame.FrameCount);
            Outputs.Add(output);
            return output;
        }
    }

    /// <summary>记录归还行为的帧池替身。</summary>
    private sealed class RecordingPool : IFramePool<AudioFrame>
    {
        public List<AudioFrame> Returned { get; } = [];

        public AudioFrame Rent() => new();

        public void Return(AudioFrame item) => Returned.Add(item);
    }
}
