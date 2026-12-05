using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Pipeline;

/// <summary>
/// <see cref="VideoPipelineConfig"/> 快照与 <see cref="VideoPipelineSetup"/> 可编辑配置的换算。
/// </summary>
/// <remarks>
/// <para>这两个类型是「调用方配置」与「Core 管线可消费的纯 BCL 委托」之间的边界。
/// Core 不认识具体的处理器类型，只认识 <c>Func&lt;VideoFrame, VideoFrame?&gt;</c>；
/// 边界走错的表现是分层倒置，靠编译依赖方向能挡住，但「快照是不是深拷贝」
/// 「改过设置后旧快照会不会跟着变」这类问题只能靠用例守。</para>
/// <para>快照一旦生成就应与后续编辑脱钩：管线在播放期间持有一份配置，
/// 若它与可编辑对象共享列表，运行期改配置就会让正在跑的管线看到半新半旧的处理器链。</para>
/// </remarks>
public sealed class VideoPipelineConfigTests
{
    /// <summary>空处理器列表生成空委托数组，而不是含空元素的数组。</summary>
    [Fact]
    public void ToTransforms_NoProcessors_ReturnsEmpty()
    {
        var config = new VideoPipelineConfig();

        config.ToTransforms().Should().BeEmpty();
    }

    /// <summary>委托按处理器在列表中的顺序生成。</summary>
    [Fact]
    public void ToTransforms_PreservesProcessorOrder()
    {
        var calls = new List<string>();
        var config = new VideoPipelineConfig
        {
            Processors = [new RecordingProcessor("first", calls), new RecordingProcessor("second", calls)],
        };

        var transforms = config.ToTransforms();
        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);
        foreach (var transform in transforms) _ = transform(frame);

        calls.Should().Equal("first", "second");
    }

    /// <summary>处理器返回 null 时委托链自身不短路，短路由处理器链负责。</summary>
    /// <remarks>
    /// 这一层只做「逐个转发」，不理解 null 的语义。用例钉住这条边界，
    /// 避免有人在这里加一层短路，与 <see cref="VideoProcessor"/> 的语义重复且可能不一致。
    /// </remarks>
    [Fact]
    public void ToTransforms_ForwardsNullToCaller()
    {
        var config = new VideoPipelineConfig { Processors = [new DroppingProcessor()] };
        using var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        var result = config.ToTransforms()[0](frame);

        result.Should().BeNull();
    }

    /// <summary>列表中的空元素被跳过。</summary>
    [Fact]
    public void ToTransforms_SkipsNullEntries()
    {
        var config = new VideoPipelineConfig
        {
            Processors = [new RecordingProcessor("a", []), null!, new RecordingProcessor("b", [])],
        };

        config.ToTransforms().Should().HaveCount(2);
    }

    /// <summary>ResetProcessors 逐个调用 Reset。</summary>
    [Fact]
    public void ResetProcessors_InvokesEveryReset()
    {
        var first = new RecordingProcessor("first", []);
        var second = new RecordingProcessor("second", []);
        var config = new VideoPipelineConfig { Processors = [first, second] };

        config.ResetProcessors();

        first.ResetCount.Should().Be(1);
        second.ResetCount.Should().Be(1);
    }

    /// <summary>默认宽高未配置、输出格式未指定、比例模式为 Uniform。</summary>
    [Fact]
    public void Defaults_AreUnconfiguredAndUniform()
    {
        var config = new VideoPipelineConfig();

        config.TargetWidth.Should().BeNull();
        config.TargetHeight.Should().BeNull();
        config.OutputPixelFormat.Should().BeNull();
        config.AspectRatio.Should().Be(AspectRatioMode.Uniform);
    }

    /// <summary>设置项随快照携带。</summary>
    [Fact]
    public void Properties_AreCarriedBySnapshot()
    {
        var config = new VideoPipelineConfig
        {
            TargetWidth = 1280,
            TargetHeight = 720,
            OutputPixelFormat = PixelFormat.NV12,
            AspectRatio = AspectRatioMode.Fill,
        };

        config.TargetWidth.Should().Be(1280);
        config.TargetHeight.Should().Be(720);
        config.OutputPixelFormat.Should().Be(PixelFormat.NV12);
        config.AspectRatio.Should().Be(AspectRatioMode.Fill);
    }

    /// <summary>Setup 的 BuildConfig 把已配置项换算进快照。</summary>
    [Fact]
    public void BuildConfig_CarriesSetupValues()
    {
        var setup = new VideoPipelineSetup
        {
            TargetWidth = 640,
            TargetHeight = 360,
            AspectRatio = AspectRatioMode.UniformToFill,
        };
        setup.Configure(new VideoSettings { OutputPixelFormat = PixelFormat.BGRA32 });

        var config = setup.BuildConfig();

        config.TargetWidth.Should().Be(640);
        config.TargetHeight.Should().Be(360);
        config.OutputPixelFormat.Should().Be(PixelFormat.BGRA32);
        config.AspectRatio.Should().Be(AspectRatioMode.UniformToFill);
    }

    /// <summary>Setup 未配置输出格式时，快照同样不指定。</summary>
    [Fact]
    public void BuildConfig_WithoutOutputFormat_LeavesItNull()
    {
        var setup = new VideoPipelineSetup();

        setup.BuildConfig().OutputPixelFormat.Should().BeNull();
    }

    /// <summary>快照包含 Setup 当前的处理器，顺序一致。</summary>
    [Fact]
    public void BuildConfig_IncludesProcessorsInOrder()
    {
        var setup = new VideoPipelineSetup();
        var first = new RecordingProcessor("first", []);
        var second = new RecordingProcessor("second", []);
        setup.AddProcessor(first);
        setup.AddProcessor(second);

        var config = setup.BuildConfig();

        config.Processors.Should().HaveCount(2);
        config.Processors[0].Should().BeSameAs(first);
        config.Processors[1].Should().BeSameAs(second);
    }

    /// <summary>加入空处理器直接拒绝。</summary>
    [Fact]
    public void AddProcessor_Null_Throws()
    {
        var setup = new VideoPipelineSetup();

        Action act = () => setup.AddProcessor(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>配置空设置为空引用直接拒绝，不静默忽略。</summary>
    [Fact]
    public void Configure_Null_Throws()
    {
        var setup = new VideoPipelineSetup();

        Action act = () => setup.Configure(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>移除处理器后不再出现在快照里。</summary>
    [Fact]
    public void RemoveProcessor_ExcludesItFromSnapshot()
    {
        var setup = new VideoPipelineSetup();
        var first = new RecordingProcessor("first", []);
        setup.AddProcessor(first);

        setup.RemoveProcessor(first);

        setup.BuildConfig().Processors.Should().BeEmpty();
    }

    /// <summary>仅记录调用顺序的测试处理器。</summary>
    private sealed class RecordingProcessor(string name, List<string> calls) : IVideoProcessor
    {
        public string Name => name;

        public bool IsEnabled { get; set; } = true;

        public int ResetCount { get; private set; }

        public void Reset() => ResetCount++;

        public VideoFrame? Process(VideoFrame frame)
        {
            calls.Add(name);
            return frame;
        }
    }

    /// <summary>丢弃当前帧的测试处理器。</summary>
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
}
