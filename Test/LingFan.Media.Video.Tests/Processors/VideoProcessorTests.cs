using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// <see cref="VideoProcessor"/> 链的顺序、短路与复位。
/// </summary>
/// <remarks>
/// <para>链的语义是「前一环的输出是后一环的输入」，并且任一环返回 null 就整链短路。
/// 顺序错了画面通常仍能出——色彩转换放在缩放之后只是多一次全尺寸转换，
/// 性能与质量都降但没人报错。用例用记录型处理器把顺序与被调用次数变成可断言的事实。</para>
/// <para>短路必须同时满足两点：后续处理器完全不被调用，且返回值确实是 null。
/// 只做后者会让下游处理器对空引用做判断，把错误藏到更远的地方。</para>
/// </remarks>
public sealed class VideoProcessorTests
{
    /// <summary>处理器按加入顺序依次执行。</summary>
    [Fact]
    public void Process_InvokesProcessorsInOrder()
    {
        var calls = new List<string>();
        var chain = new VideoProcessor();
        chain.AddProcessor(new RecordingProcessor("first", calls));
        chain.AddProcessor(new RecordingProcessor("second", calls));
        chain.AddProcessor(new RecordingProcessor("third", calls));
        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        var result = chain.Process(frame);

        calls.Should().Equal("first", "second", "third");
        result.Should().BeSameAs(frame);
    }

    /// <summary>前一环返回的帧被交给后一环。</summary>
    [Fact]
    public void Process_PassesOutputOfEachStageToNext()
    {
        var seen = new List<VideoFrame>();
        var chain = new VideoProcessor();
        chain.AddProcessor(new ReplacingProcessor(seen));
        chain.AddProcessor(new RecordingProcessor("sink", [], seen));
        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        chain.Process(frame);

        seen.Should().HaveCount(2);
        seen[0].Should().BeSameAs(frame);
        seen[1].Should().NotBeSameAs(frame);
    }

    /// <summary>某一环返回 null 时整链短路，后续处理器不被调用。</summary>
    [Fact]
    public void Process_NullFromStage_ShortCircuitsChain()
    {
        var calls = new List<string>();
        var chain = new VideoProcessor();
        chain.AddProcessor(new RecordingProcessor("first", calls));
        chain.AddProcessor(new DroppingProcessor());
        chain.AddProcessor(new RecordingProcessor("never", calls));
        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        var result = chain.Process(frame);

        result.Should().BeNull();
        calls.Should().Equal("first");
    }

    /// <summary>空链原样返回输入帧。</summary>
    [Fact]
    public void Process_EmptyChain_ReturnsInput()
    {
        var chain = new VideoProcessor();
        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        chain.Process(frame).Should().BeSameAs(frame);
    }

    /// <summary>Reset 调用每个处理器的 Reset，用于定位后清空跨帧状态。</summary>
    [Fact]
    public void Reset_InvokesEveryProcessorReset()
    {
        var first = new RecordingProcessor("first", []);
        var second = new RecordingProcessor("second", []);
        var chain = new VideoProcessor();
        chain.AddProcessor(first);
        chain.AddProcessor(second);

        chain.Reset();

        first.ResetCount.Should().Be(1);
        second.ResetCount.Should().Be(1);
    }

    /// <summary>加入空处理器直接拒绝，避免运行时才空引用。</summary>
    [Fact]
    public void AddProcessor_Null_Throws()
    {
        var chain = new VideoProcessor();

        Action act = () => chain.AddProcessor(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>移除后不再执行该处理器。</summary>
    [Fact]
    public void RemoveProcessor_StopsInvokingIt()
    {
        var calls = new List<string>();
        var first = new RecordingProcessor("first", calls);
        var second = new RecordingProcessor("second", calls);
        var chain = new VideoProcessor();
        chain.AddProcessor(first);
        chain.AddProcessor(second);

        chain.RemoveProcessor(first);

        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);
        chain.Process(frame);

        calls.Should().Equal("second");
        chain.Processors.Should().ContainSingle();
    }

    /// <summary>
    /// 处理器抛异常且未自行释放输入帧时，链兜底释放当前输入帧并原样传播异常，后续处理器不被调用。
    /// 失败证明异常路径遗留输入帧所有权，帧池壳与资源无法回收。
    /// </summary>
    [Fact]
    public void Process_WhenProcessorThrows_DisposesInputFrameAndPropagates()
    {
        var calls = new List<string>();
        var chain = new VideoProcessor();
        chain.AddProcessor(new RecordingProcessor("first", calls));
        chain.AddProcessor(new ThrowingProcessor("boom", calls, disposeInput: false));
        chain.AddProcessor(new RecordingProcessor("never", calls));
        var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);
        var resource = (SoftwareFrameResource)frame.Resource!;

        Action act = () => chain.Process(frame);

        act.Should().Throw<InvalidOperationException>().WithMessage("boom");
        calls.Should().Equal("first", "boom");
        frame.IsDisposed.Should().BeTrue("处理器取得所有权后抛异常，链须兜底释放输入帧");
        resource.IsDisposed.Should().BeTrue("输入帧资源须随帧释放");
    }

    /// <summary>
    /// 处理器已自行释放输入帧后再抛异常：链的幂等兜底不得重复释放资源。
    /// </summary>
    [Fact]
    public void Process_WhenProcessorThrowsAfterDisposingInput_ReleasesResourceOnce()
    {
        var chain = new VideoProcessor();
        chain.AddProcessor(new ThrowingProcessor("boom", [], disposeInput: true));
        var resource = new TrackingResource();
        var frame = new VideoFrame(2, 2, PixelFormat.BGRA32, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);

        Action act = () => chain.Process(frame);

        act.Should().Throw<InvalidOperationException>().WithMessage("boom");
        frame.IsDisposed.Should().BeTrue();
        resource.DisposeCount.Should().Be(1, "处理器已释放输入帧，链的兜底释放须幂等");
    }

    /// <summary>仅记录调用的测试处理器。</summary>
    private sealed class RecordingProcessor(string name, List<string> calls, List<VideoFrame>? seen = null) : IVideoProcessor
    {
        public string Name => name;

        public bool IsEnabled { get; set; } = true;

        public int ResetCount { get; private set; }

        public void Reset() => ResetCount++;

        public VideoFrame? Process(VideoFrame frame)
        {
            calls.Add(name);
            seen?.Add(frame);
            return frame;
        }
    }

    /// <summary>把输入换成新帧的测试处理器，用于验证帧在环间传递。</summary>
    private sealed class ReplacingProcessor(List<VideoFrame> seen) : IVideoProcessor
    {
        public string Name => "replacing";

        public bool IsEnabled { get; set; } = true;

        public void Reset()
        {
        }

        public VideoFrame? Process(VideoFrame frame)
        {
            seen.Add(frame);
            var replacement = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 9, 9, 9);
            frame.Dispose();
            return replacement;
        }
    }

    /// <summary>丢弃当前帧的测试处理器，模拟降帧等「本帧不入管线」的情形。</summary>
    private sealed class DroppingProcessor : IVideoProcessor
    {
        public string Name => "dropping";

        public bool IsEnabled { get; set; } = true;

        public void Reset()
        {
        }

        public VideoFrame? Process(VideoFrame frame)
        {
            frame.Dispose();
            return null;
        }
    }

    /// <summary>抛出异常并可选释放输入帧的测试处理器，用于验证链的异常兜底所有权。</summary>
    private sealed class ThrowingProcessor(string name, List<string> calls, bool disposeInput) : IVideoProcessor
    {
        public string Name => name;

        public bool IsEnabled { get; set; } = true;

        public void Reset()
        {
        }

        public VideoFrame? Process(VideoFrame frame)
        {
            calls.Add(name);
            if (disposeInput)
                frame.Dispose();
            throw new InvalidOperationException("boom");
        }
    }

    /// <summary>记录 Dispose 次数的测试资源。</summary>
    private sealed class TrackingResource : IFrameResource
    {
        public int DisposeCount { get; private set; }

        public int Width => 2;

        public int Height => 2;

        public PixelFormat Format => PixelFormat.BGRA32;

        public void Dispose() => DisposeCount++;
    }
}
