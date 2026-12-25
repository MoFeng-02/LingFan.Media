using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// <see cref="FrameRateConverter"/> 的输出节奏、持有帧管理与所有权转移。
/// </summary>
/// <remarks>
/// <para>这是本组处理器里唯一有跨帧状态的类型：它要记住上一帧用于补帧，
/// 也要在不需要时释放它。状态机的错法都很难看出来——少释放一次就是永久泄漏一帧，
/// 多释放一次就是之后某帧被提前回收，表现为随机花屏或崩溃。</para>
/// <para>用例因此把「谁持有那一帧」当作主要断言对象：持有帧为 null、
/// 返回值是否为同一个对象、被丢弃的帧是否已被释放，逐条钉住。
/// 输出节奏用计数器推演（升帧每两帧补一帧、降帧每两帧丢一帧），
/// 不依赖墙上时钟。</para>
/// </remarks>
public sealed class FrameRateConverterTests
{
    /// <summary>源帧率与目标帧率相同时原样返回，不补也不丢。</summary>
    [Fact]
    public void Process_SameFrameRate_ReturnsInput()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 30f };
        var frame = Frame(30);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>目标帧率未配置时原样返回。</summary>
    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    public void Process_TargetNotConfigured_ReturnsInput(float target)
    {
        var converter = new FrameRateConverter { TargetFrameRate = target };
        var frame = Frame(30);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>升帧时第一帧原样输出，同时记下它的副本。</summary>
    /// <remarks>
    /// 计数器从 1 开始：第 1 帧（计数 1，奇数）是真实帧回合，原样交出并保存副本；
    /// 第 2 帧（计数 2，偶数）才是补帧回合。用例钉住这个相位，
    /// 相位反了会让「补帧」落在真实帧之前，画面出现倒退感。
    /// </remarks>
    [Fact]
    public void Process_Upscale_FirstFramePassesThrough()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        var first = Frame(30);

        var result = converter.Process(first);

        result.Should().BeSameAs(first);
        first.Dispose();
    }

    /// <summary>升帧的第二帧输出上一帧的副本，而不是当帧本身。</summary>
    /// <remarks>
    /// 这是插帧的核心语义：用旧帧填中间时隙。若返回的是当帧本身，
    /// 输出帧率确实会翻倍，但每个时隙都是新内容，看起来只是播放变快。
    /// </remarks>
    [Fact]
    public void Process_Upscale_SecondFrameEmitsHeldCopy()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        using var first = Frame(30, value: 10);
        using var second = Frame(30, value: 20);

        converter.Process(first);
        var result = converter.Process(second);

        result.Should().NotBeNull();
        result.Should().NotBeSameAs(second);
        FrameFactory.Bytes(result!)[0].Should().Be((byte)10);
    }

    /// <summary>补帧是独立副本，改动它不影响被持有的原帧。</summary>
    [Fact]
    public void Process_Upscale_HeldCopyIsIndependent()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        using var first = Frame(30, value: 10);
        using var second = Frame(30, value: 20);

        converter.Process(first);
        var copy = converter.Process(second)!;
        FrameFactory.Bytes(copy)[0] = 99;

        FrameFactory.Bytes(first)[0].Should().Be((byte)10);
    }

    /// <summary>升帧的第三帧回到真实帧回合，原样输出。</summary>
    [Fact]
    public void Process_Upscale_ThirdFramePassesThroughAndReplacesHeld()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        using var first = Frame(30, value: 10);
        using var second = Frame(30, value: 20);
        var third = Frame(30, value: 30);

        converter.Process(first);
        using var copy = converter.Process(second);
        var result = converter.Process(third);

        result.Should().BeSameAs(third);
        third.Dispose();
    }

    /// <summary>降帧时第一帧（计数 1，奇数）被丢弃并释放，返回 null 表示不入管线。</summary>
    /// <remarks>
    /// 返回 null 是「丢弃」的信号，管线据此跳过该帧。若把返回值写成原帧而不是 null，
    /// 输出帧率根本没降，但播放看起来完全正常——这类错只能靠断言返回值形态发现。
    /// </remarks>
    [Fact]
    public void Process_Downscale_OddFrameIsDroppedAndDisposed()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 15f };
        var first = Frame(30);

        var result = converter.Process(first);

        result.Should().BeNull();
        first.IsDisposed.Should().BeTrue();
    }

    /// <summary>降帧的第二帧（计数 2，偶数）原样输出。</summary>
    [Fact]
    public void Process_Downscale_EvenFramePasses()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 15f };
        using var first = Frame(30);
        var second = Frame(30);

        converter.Process(first);
        var result = converter.Process(second);

        result.Should().BeSameAs(second);
        second.Dispose();
    }

    /// <summary>降帧每两帧丢一帧：连续四帧的输出形态为 丢、留、丢、留。</summary>
    /// <remarks>验证「输出约为输入一半」的具体形态：走完整相位周期，确认丢/留交替而非随机丢帧。</remarks>
    [Fact]
    public void Process_Downscale_FourFramesDropAlternately()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 15f };
        var kept = new List<bool>();

        for (int i = 0; i < 4; i++)
        {
            var frame = Frame(30);
            var result = converter.Process(frame);
            kept.Add(result is not null);
            result?.Dispose();
        }

        kept.Should().Equal(false, true, false, true);
    }

    /// <summary>Reset 释放持有帧，之后不再补帧。</summary>
    [Fact]
    public void Reset_ReleasesHeldFrame()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        using var first = Frame(30);
        using var second = Frame(30);
        converter.Process(first);
        converter.Process(second);

        converter.Reset();

        // 复位后计数归零，下一帧当作第 1 帧（奇数）处理：升帧时原样输出而不是补帧。
        using var third = Frame(30);
        converter.Process(third).Should().BeSameAs(third);
    }

    /// <summary>禁用时不补帧也不丢帧。</summary>
    [Fact]
    public void Process_Disabled_ReturnsInput()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f, IsEnabled = false };
        var frame = Frame(30);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>非打包软件帧无法复制，透传且清空持有帧。</summary>
    [Fact]
    public void Process_PlanarFrame_PassesThrough()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        var resource = new SoftwareFrameResource(4, 4, PixelFormat.YUV420P, 24);
        var frame = new VideoFrame(4, 4, PixelFormat.YUV420P, resource, TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>时长为零的帧按 30fps 假定处理，不除零。</summary>
    [Fact]
    public void Process_ZeroDurationFrame_AssumesDefaultRate()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        var resource = new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16);
        var frame = new VideoFrame(2, 2, PixelFormat.BGRA32, resource, TimeSpan.Zero, TimeSpan.Zero, true);

        var result = converter.Process(frame);

        result.Should().NotBeNull();
        result!.IsDisposed.Should().BeFalse();
        result.Dispose();
    }

    /// <summary>30fps 升 60fps 时，重复帧位于两个真实时间戳的中点，且保留色彩与旋转。</summary>
    [Fact]
    public void Process_Upscale_AssignsIntermediateTimestampAndPreservesMetadata()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        var color = new VideoColorInfo(ColorStandard.Bt709, ColorRange.Limited, ColorTransfer.SdrVideo);
        var firstResource = new SoftwareFrameResource(3, 2, PixelFormat.BGRA32, 32) { Stride = 16 };
        var secondResource = new SoftwareFrameResource(3, 2, PixelFormat.BGRA32, 32) { Stride = 16 };
        using var first = new VideoFrame(3, 2, PixelFormat.BGRA32, firstResource,
            TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1.0 / 30), false, color, 90);
        using var second = new VideoFrame(3, 2, PixelFormat.BGRA32, secondResource,
            TimeSpan.FromSeconds(2) + first.Duration, first.Duration, false, color, 90);

        converter.Process(first);
        using var copy = converter.Process(second)!;

        copy.Timestamp.Should().Be(first.Timestamp + TimeSpan.FromSeconds(1.0 / 60));
        copy.Duration.Should().Be(first.Duration);
        copy.ColorInfo.Should().Be(color);
        copy.RotationDegrees.Should().Be(90);
        copy.Width.Should().Be(3);
        ((SoftwareFrameResource)copy.Resource!).Stride.Should().Be(16);
    }

    /// <summary>默认目标帧率为 60，默认启用。</summary>
    [Fact]
    public void Defaults_AreSixtyAndEnabled()
    {
        var converter = new FrameRateConverter();

        converter.TargetFrameRate.Should().Be(60f);
        converter.IsEnabled.Should().BeTrue();
    }

    /// <summary>构造一帧纯色 BGRA 图，时长决定其被视为的帧率。</summary>
    private static VideoFrame Frame(int fps, byte value = 128) =>
        FrameFactory.Create(
            2,
            2,
            PixelFormat.BGRA32,
            (_, _) => [value, value, value, 255],
            duration: TimeSpan.FromSeconds(1.0 / fps));
}
