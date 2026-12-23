using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// 内置处理器的异常路径所有权：输入数据长度不足或目标帧分配失败触发异常时，
/// 已取得的输入帧与局部新建资源都必须被释放，且异常原样传播。
/// </summary>
/// <remarks>
/// 用外部内存构造「宽度/高度声明大于实际字节数」的坏帧触发切片与索引异常，
/// 以帧与资源的 <see cref="IDisposableFrame.IsDisposed"/> / <see cref="SoftwareFrameResource.IsDisposed"/>
/// 断言终态释放；成功路径的所有权语义由各处理器既有用例覆盖。
/// </remarks>
public sealed class ProcessorExceptionOwnershipTests
{
    /// <summary>缩放时源数据短于所需长度：抛异常且输入帧及其资源已释放。</summary>
    [Fact]
    public void ScalingProcessor_ShortSourceData_DisposesInputAndThrows()
    {
        var processor = new ScalingProcessor(2, 2) { Algorithm = ScalingAlgorithm.Nearest };
        var frame = ShortFrame(4, 4, PixelFormat.BGRA32, dataLength: 8);
        var resource = (SoftwareFrameResource)frame.Resource!;

        Action act = () => processor.Process(frame);

        act.Should().Throw<ArgumentOutOfRangeException>();
        frame.IsDisposed.Should().BeTrue("处理器取得输入所有权后抛异常，必须释放输入帧");
        resource.IsDisposed.Should().BeTrue("输入帧资源必须随帧释放");
    }

    /// <summary>目标帧分配失败（尺寸字节数溢出为非法长度）：抛异常且输入帧已释放。</summary>
    [Fact]
    public void ScalingProcessor_DestinationAllocationFails_DisposesInputAndThrows()
    {
        var processor = new ScalingProcessor(int.MaxValue, 1) { Algorithm = ScalingAlgorithm.Nearest };
        var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);
        var resource = (SoftwareFrameResource)frame.Resource!;

        Action act = () => processor.Process(frame);

        act.Should().Throw<Exception>();
        frame.IsDisposed.Should().BeTrue("目标帧分配失败时输入帧所有权已归处理器，必须释放");
        resource.IsDisposed.Should().BeTrue();
    }

    /// <summary>色彩转换时源数据短于所需长度：抛异常且输入帧及其资源已释放。</summary>
    [Fact]
    public void ColorSpaceConverter_ShortSourceData_DisposesInputAndThrows()
    {
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32);
        var frame = ShortFrame(4, 2, PixelFormat.BGRA32, dataLength: 8);
        var resource = (SoftwareFrameResource)frame.Resource!;

        Action act = () => converter.Process(frame);

        act.Should().Throw<ArgumentOutOfRangeException>();
        frame.IsDisposed.Should().BeTrue("处理器取得输入所有权后抛异常，必须释放输入帧");
        resource.IsDisposed.Should().BeTrue();
    }

    /// <summary>去隔行时源数据短于所需长度：抛异常且输入帧及其资源已释放。</summary>
    [Fact]
    public void Deinterlacer_ShortSourceData_DisposesInputAndThrows()
    {
        var deinterlacer = new Deinterlacer(DeinterlaceMode.Blend);
        var frame = ShortFrame(2, 2, PixelFormat.BGRA32, dataLength: 8);
        var resource = (SoftwareFrameResource)frame.Resource!;

        Action act = () => deinterlacer.Process(frame);

        act.Should().Throw<ArgumentOutOfRangeException>();
        frame.IsDisposed.Should().BeTrue("处理器取得输入所有权后抛异常，必须释放输入帧");
        resource.IsDisposed.Should().BeTrue();
    }

    /// <summary>
    /// 升帧率的插帧回合返回上一帧副本，当前输入帧被该回合丢弃，须由处理器释放而不是留给调用方泄漏。
    /// </summary>
    [Fact]
    public void FrameRateConverter_UpscaleInterpolation_DisposesDroppedInput()
    {
        var converter = new FrameRateConverter { TargetFrameRate = 60f };
        var first = FrameFactory.Create(2, 2, PixelFormat.BGRA32, (_, _) => [10, 0, 0, 255],
            duration: TimeSpan.FromSeconds(1.0 / 30));
        var second = FrameFactory.Create(2, 2, PixelFormat.BGRA32, (_, _) => [20, 0, 0, 255],
            duration: TimeSpan.FromSeconds(1.0 / 30));

        var firstResult = converter.Process(first);
        firstResult.Should().BeSameAs(first);
        first.Dispose();

        using var interpolated = converter.Process(second)!;

        interpolated.Should().NotBeNull();
        interpolated.Should().NotBeSameAs(second);
        second.IsDisposed.Should().BeTrue("插帧回合丢弃的输入帧须由处理器释放");
        converter.Reset();
    }

    /// <summary>构造声明尺寸大于外部数据长度的打包软件帧。</summary>
    private static VideoFrame ShortFrame(int width, int height, PixelFormat format, int dataLength)
    {
        var data = new byte[dataLength];
        var resource = new SoftwareFrameResource(width, height, format, (Memory<byte>)data);
        return new VideoFrame(width, height, format, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
    }
}
