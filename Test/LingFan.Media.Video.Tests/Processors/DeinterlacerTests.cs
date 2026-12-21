using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// <see cref="Deinterlacer"/> 的行配对与插值方向。
/// </summary>
/// <remarks>
/// <para>去隔行要做的是把两个半帧合成一个整帧。错法的表现是「画面上下抖动」
/// 或「横向条纹」——只在隔行源的奇数行上看得出，逐行扫描源根本遇不到，
/// 所以不容易在日常播放里发现。</para>
/// <para>用例在奇偶行给出截然不同的值，于是每个输出行的来源都能被单独读出：
/// 取值落在两者之间说明做了插值，等于某一个说明做了复制。</para>
/// </remarks>
public sealed class DeinterlacerTests
{
    /// <summary>Blend 模式把相邻两行取平均，输出行落在两者之间。</summary>
    [Fact]
    public void Process_BlendMode_AveragesAdjacentRows()
    {
        var deinterlacer = new Deinterlacer(DeinterlaceMode.Blend);
        var frame = FrameFactory.Create(
            2,
            2,
            PixelFormat.BGRA32,
            (_, y) => y == 0 ? [0, 0, 0, 255] : [200, 200, 200, 255]);

        using var result = deinterlacer.Process(frame)!;

        // 第 0 行配对的 top=0、bot=1，平均为 100；第 1 行配对同样取 0 与 1。
        FrameFactory.Pixel(result, 0, 0)[0].Should().Be((byte)100);
        FrameFactory.Pixel(result, 0, 1)[0].Should().Be((byte)100);
    }

    /// <summary>Bob 模式复制偶数行到下一行，不做平均。</summary>
    [Fact]
    public void Process_BobMode_CopiesTopRowDown()
    {
        var deinterlacer = new Deinterlacer(DeinterlaceMode.Bob);
        var frame = FrameFactory.Create(
            2,
            2,
            PixelFormat.BGRA32,
            (_, y) => y == 0 ? [10, 10, 10, 255] : [200, 200, 200, 255]);

        using var result = deinterlacer.Process(frame)!;

        FrameFactory.Pixel(result, 0, 0)[0].Should().Be((byte)10);
        FrameFactory.Pixel(result, 0, 1)[0].Should().Be((byte)10);
    }

    /// <summary>Yadif 当前复用 Blend 路径，输出与 Blend 一致。</summary>
    /// <remarks>这不是「接近」而是完全相同：两者走同一个分支，用例把它钉成确定语义。</remarks>
    [Fact]
    public void Process_YadifMode_MatchesBlendOutput()
    {
        var blend = FrameFactory.Create(
            2,
            4,
            PixelFormat.BGRA32,
            (_, y) => [(byte)(y * 20), 0, 0, 255]);
        using var blendResult = new Deinterlacer(DeinterlaceMode.Blend).Process(blend)!;

        var yadif = FrameFactory.Create(
            2,
            4,
            PixelFormat.BGRA32,
            (_, y) => [(byte)(y * 20), 0, 0, 255]);
        using var yadifResult = new Deinterlacer(DeinterlaceMode.Yadif).Process(yadif)!;

        FrameFactory.Bytes(yadifResult).ToArray().Should().Equal(FrameFactory.Bytes(blendResult).ToArray());
    }

    /// <summary>输出尺寸与像素格式与输入一致。</summary>
    [Fact]
    public void Process_PreservesDimensionsAndFormat()
    {
        var deinterlacer = new Deinterlacer();
        var frame = FrameFactory.Solid(5, 3, PixelFormat.BGRA32, 1, 2, 3);

        using var result = deinterlacer.Process(frame)!;

        result.Width.Should().Be(5);
        result.Height.Should().Be(3);
        result.Format.Should().Be(PixelFormat.BGRA32);
    }

    /// <summary>纯色图去隔行后仍是同一颜色，不引入亮度偏移。</summary>
    [Fact]
    public void Process_SolidImage_KeepsColor()
    {
        var deinterlacer = new Deinterlacer(DeinterlaceMode.Blend);
        var frame = FrameFactory.Solid(4, 4, PixelFormat.BGRA32, 64, 128, 192);

        using var result = deinterlacer.Process(frame)!;

        var bytes = FrameFactory.Bytes(result);
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i].Should().Be((byte)64);
            bytes[i + 1].Should().Be((byte)128);
            bytes[i + 2].Should().Be((byte)192);
        }
    }

    /// <summary>高度为奇数时最后一行仍被正确处理，不越界。</summary>
    /// <remarks>奇数高度是奇数行索引的边界：配对 <c>top + 1</c> 会指向帧外，必须被钳制。</remarks>
    [Theory]
    [InlineData(DeinterlaceMode.Blend)]
    [InlineData(DeinterlaceMode.Bob)]
    public void Process_OddHeight_HandlesLastRowWithoutOverrun(DeinterlaceMode mode)
    {
        var deinterlacer = new Deinterlacer(mode);
        var frame = FrameFactory.Create(
            2,
            3,
            PixelFormat.BGRA32,
            (_, y) => [(byte)(y * 50), 0, 0, 255]);

        using var result = deinterlacer.Process(frame)!;

        result.Height.Should().Be(3);
        FrameFactory.Bytes(result).Length.Should().Be(2 * 3 * 4);
    }

    /// <summary>接管输入帧并保留时间戳与关键帧标记。</summary>
    [Fact]
    public void Process_TakesOwnershipAndPreservesMetadata()
    {
        var deinterlacer = new Deinterlacer();
        var timestamp = TimeSpan.FromMilliseconds(250);
        var frame = FrameFactory.Create(
            2,
            2,
            PixelFormat.BGRA32,
            (_, _) => [1, 2, 3, 4],
            timestamp,
            TimeSpan.FromMilliseconds(40),
            keyFrame: false);

        using var result = deinterlacer.Process(frame)!;

        frame.IsDisposed.Should().BeTrue();
        result.Timestamp.Should().Be(timestamp);
        result.KeyFrame.Should().BeFalse();
    }

    /// <summary>禁用时原样返回。</summary>
    [Fact]
    public void Process_Disabled_ReturnsSameFrame()
    {
        var deinterlacer = new Deinterlacer { IsEnabled = false };
        var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        deinterlacer.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>平面格式透传同一个对象。</summary>
    [Fact]
    public void Process_PlanarFrame_PassesThrough()
    {
        var deinterlacer = new Deinterlacer();
        var resource = new SoftwareFrameResource(4, 4, PixelFormat.NV12, 24);
        var frame = new VideoFrame(4, 4, PixelFormat.NV12, resource, TimeSpan.Zero, TimeSpan.Zero, true);

        deinterlacer.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>默认模式为 Blend。</summary>
    [Fact]
    public void DefaultMode_IsBlend()
    {
        var deinterlacer = new Deinterlacer();

        deinterlacer.Mode.Should().Be(DeinterlaceMode.Blend);
        deinterlacer.IsEnabled.Should().BeTrue();
    }
}
