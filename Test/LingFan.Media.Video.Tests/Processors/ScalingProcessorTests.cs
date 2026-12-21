using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// <see cref="ScalingProcessor"/> 的采样点选择、尺寸透传与所有权转移。
/// </summary>
/// <remarks>
/// <para>缩放的错法不是「画面没了」，而是「画面边缘被拉花」或「整体偏了一像素」。
/// 最近邻缩放对采样点公式极其敏感：把 <c>dx * sw / dw</c> 写成 <c>dx * (sw / dw)</c>，
/// 整数除法先把比例截断成 1，输出就变成了几乎不缩放的图。用例用非整数倍缩放
/// （4x4 缩到 3x3）把这类错法逼出来。</para>
/// <para>双线性的权重必须落在 0 到 1 之间，越界会读到相邻行或产生过冲；
/// 用例在纯色图上断言输出仍是同一颜色，这同时覆盖了权重和为 1 的要求。</para>
/// </remarks>
public sealed class ScalingProcessorTests
{
    /// <summary>尺寸已匹配时原样返回，不创建新资源。</summary>
    [Fact]
    public void Process_TargetMatchesSource_ReturnsSameFrame()
    {
        var processor = new ScalingProcessor(4, 4);
        var frame = FrameFactory.Solid(4, 4, PixelFormat.BGRA32, 10, 20, 30);

        processor.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>未配置目标尺寸时原样返回。</summary>
    [Theory]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    [InlineData(0, 0)]
    public void Process_TargetNotConfigured_ReturnsSameFrame(int width, int height)
    {
        var processor = new ScalingProcessor(width, height);
        var frame = FrameFactory.Solid(4, 4, PixelFormat.BGRA32, 10, 20, 30);

        processor.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>最近邻放大尺寸正确，输出帧的宽高与目标一致。</summary>
    [Fact]
    public void Process_Nearest_ProducesTargetDimensions()
    {
        var processor = new ScalingProcessor(8, 6) { Algorithm = ScalingAlgorithm.Nearest };
        var frame = FrameFactory.Solid(4, 3, PixelFormat.BGRA32, 10, 20, 30);

        using var result = processor.Process(frame)!;

        result.Width.Should().Be(8);
        result.Height.Should().Be(6);
    }

    /// <summary>最近邻放大时每个目标像素取自正确的源像素。</summary>
    /// <remarks>
    /// 2x2 源放大到 4x4，每格来源是 (x/2, y/2)。用例给四个象限不同颜色，
    /// 任何采样点偏移都会让象限边界错位。
    /// </remarks>
    [Fact]
    public void Process_Nearest_DoublingCopiesQuadrants()
    {
        var processor = new ScalingProcessor(4, 4) { Algorithm = ScalingAlgorithm.Nearest };
        var frame = FrameFactory.Create(
            2,
            2,
            PixelFormat.BGRA32,
            (x, y) => x == 0 && y == 0 ? [0, 0, 0, 255]
                    : x == 1 && y == 0 ? [10, 10, 10, 255]
                    : x == 0 ? [20, 20, 20, 255]
                    : [30, 30, 30, 255]);

        using var result = processor.Process(frame)!;

        FrameFactory.Pixel(result, 0, 0)[0].Should().Be((byte)0);
        FrameFactory.Pixel(result, 3, 0)[0].Should().Be((byte)10);
        FrameFactory.Pixel(result, 0, 3)[0].Should().Be((byte)20);
        FrameFactory.Pixel(result, 3, 3)[0].Should().Be((byte)30);

        // 中间两行两列不能只靠四角推断：纵向公式写成 dy * sh / (dh + 1) 时，
        // 首行与末行仍映射到 sy = 0 与 sy = 1，只有 1、2 行整体上移才暴露。
        FrameFactory.Pixel(result, 0, 1)[0].Should().Be((byte)0);
        FrameFactory.Pixel(result, 0, 2)[0].Should().Be((byte)20);
        FrameFactory.Pixel(result, 1, 0)[0].Should().Be((byte)0);
        FrameFactory.Pixel(result, 2, 0)[0].Should().Be((byte)10);
        FrameFactory.Pixel(result, 2, 2)[0].Should().Be((byte)30);
    }

    /// <summary>
    /// 非整数倍缩小时采样点按比例映射，不是先把比例截断成整数。
    /// </summary>
    /// <remarks>
    /// 5 缩到 3 是关键取值：正确公式 <c>(dx * 5) / 3</c> 给出 0、1、3，
    /// 而把比例先做整数除法写成 <c>dx * (5 / 3)</c> 会给出 0、1、2。
    /// 两者只在最后一列分道扬镳——用 4 缩 3 时两种写法结果相同，测不出差别。
    /// </remarks>
    [Fact]
    public void Process_Nearest_DownscaleUsesProportionalMapping()
    {
        var processor = new ScalingProcessor(3, 1) { Algorithm = ScalingAlgorithm.Nearest };
        var frame = FrameFactory.Create(
            5,
            1,
            PixelFormat.BGRA32,
            (x, _) => [(byte)(x * 10), 0, 0, 255]);

        using var result = processor.Process(frame)!;

        // 输出为 3 像素 BGRA，只看每像素首字节的 B 分量。
        var bytes = Bytes(result);
        bytes[0].Should().Be((byte)0);
        bytes[4].Should().Be((byte)10);
        bytes[8].Should().Be((byte)30);
    }

    /// <summary>
    /// 非整数倍放大时纵向采样点按比例映射，不是先把比例截断成整数。
    /// </summary>
    /// <remarks>
    /// 纵向是横向容易漏掉的一维：只断言四角时，<c>dy * sh / (dh + 1)</c> 这类错法在
    /// 首末行仍能取到 0 与末行，看不出差别。5 缩 2 让正确公式 <c>(dy * 5) / 2</c>
    /// 给出 0 与 2，而 <c>(dy * 5) / 3</c> 给出 0 与 1，只有第二行分道。
    /// </remarks>
    [Fact]
    public void Process_Nearest_DownscaleMapsRowsProportionally()
    {
        var processor = new ScalingProcessor(1, 2) { Algorithm = ScalingAlgorithm.Nearest };
        var frame = FrameFactory.Create(
            1,
            5,
            PixelFormat.BGRA32,
            (_, y) => [(byte)(y * 10), 0, 0, 255]);

        using var result = processor.Process(frame)!;

        FrameFactory.Pixel(result, 0, 0)[0].Should().Be((byte)0);
        FrameFactory.Pixel(result, 0, 1)[0].Should().Be((byte)20);
    }

    /// <summary>双线性在纯色图上不改变颜色，说明权重和为 1 且无过冲。</summary>
    [Fact]
    public void Process_Bilinear_SolidImageKeepsColor()
    {
        var processor = new ScalingProcessor(7, 5) { Algorithm = ScalingAlgorithm.Bilinear };
        var frame = FrameFactory.Solid(3, 2, PixelFormat.BGRA32, 40, 80, 120);

        using var result = processor.Process(frame)!;

        Bytes(result).ToArray().Should().OnlyContain(v => v == 40 || v == 80 || v == 120 || v == 255);
    }

    /// <summary>双线性缩小时的输出介于源图像的最小与最大分量之间，不产生过冲。</summary>
    [Fact]
    public void Process_Bilinear_DoesNotOvershootSourceRange()
    {
        var processor = new ScalingProcessor(5, 5) { Algorithm = ScalingAlgorithm.Bilinear };
        var frame = FrameFactory.Create(2, 2, PixelFormat.BGRA32, (x, y) => (x + y) % 2 == 0
            ? [0, 0, 0, 255]
            : [200, 200, 200, 255]);

        using var result = processor.Process(frame)!;

        var bytes = Bytes(result);
        for (int i = 0; i < bytes.Length; i += 4)
            bytes[i].Should().BeInRange((byte)0, (byte)200);
    }

    /// <summary>转换后接管旧帧并保留时间戳、时长与关键帧标记。</summary>
    [Fact]
    public void Process_TakesOwnershipAndPreservesMetadata()
    {
        var processor = new ScalingProcessor(2, 2);
        var timestamp = TimeSpan.FromMilliseconds(500);
        var duration = TimeSpan.FromMilliseconds(33);
        var frame = FrameFactory.Create(
            4,
            4,
            PixelFormat.BGRA32,
            (_, _) => [1, 2, 3, 4],
            timestamp,
            duration,
            keyFrame: false);

        using var result = processor.Process(frame)!;

        frame.IsDisposed.Should().BeTrue();
        result.Timestamp.Should().Be(timestamp);
        result.Duration.Should().Be(duration);
        result.KeyFrame.Should().BeFalse();
    }

    /// <summary>禁用时不做任何缩放，原样返回。</summary>
    [Fact]
    public void Process_Disabled_ReturnsSameFrame()
    {
        var processor = new ScalingProcessor(2, 2) { IsEnabled = false };
        var frame = FrameFactory.Solid(4, 4, PixelFormat.BGRA32, 1, 2, 3);

        processor.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>非打包软件帧无法直接缩放，透传同一个对象。</summary>
    [Fact]
    public void Process_PlanarFrame_PassesThrough()
    {
        var processor = new ScalingProcessor(2, 2);
        var resource = new SoftwareFrameResource(4, 4, PixelFormat.YUV420P, 24);
        var frame = new VideoFrame(4, 4, PixelFormat.YUV420P, resource, TimeSpan.Zero, TimeSpan.Zero, true);

        processor.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>默认算法为双线性，默认目标尺寸未配置。</summary>
    [Fact]
    public void Defaults_AreBilinearAndUnconfigured()
    {
        var processor = new ScalingProcessor();

        processor.Algorithm.Should().Be(ScalingAlgorithm.Bilinear);
        processor.TargetWidth.Should().Be(0);
        processor.TargetHeight.Should().Be(0);
        processor.IsEnabled.Should().BeTrue();
    }

    /// <summary>Bicubic 当前复用双线性路径，输出仍落在源分量范围内。</summary>
    [Fact]
    public void Process_Bicubic_FallsBackToBilinearRange()
    {
        var processor = new ScalingProcessor(6, 6) { Algorithm = ScalingAlgorithm.Bicubic };
        var frame = FrameFactory.Create(2, 2, PixelFormat.BGRA32, (x, _) => x == 0
            ? [50, 50, 50, 255]
            : [150, 150, 150, 255]);

        using var result = processor.Process(frame)!;

        var bytes = Bytes(result);
        for (int i = 0; i < bytes.Length; i += 4)
            bytes[i].Should().BeInRange((byte)50, (byte)150);
    }

    /// <summary>取回帧字节的简写。</summary>
    private static Span<byte> Bytes(VideoFrame frame) => FrameFactory.Bytes(frame);
}
