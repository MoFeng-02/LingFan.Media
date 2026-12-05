using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// <see cref="ColorSpaceConverter"/> 的 R/B 通道交换与透传边界。
/// </summary>
/// <remarks>
/// <para>BGRA 与 RGBA 的差別只在首尾字节的位置。交换写错一半时画面不会消失，
/// 只会整体偏色——蓝色和红色对调后，天空变红、皮肤变青，但每张截图「看起来还能看」，
/// 因此靠肉眼过一遍很容易漏。用例逐字节钉住交换结果，并断言绿通道与 alpha 不动。</para>
/// <para>只支持 BGRA32 与 RGBA32 之间的互换：RGB24 与平面格式一律透传。
/// 透传必须是「返回同一个对象」，不是「返回内容相同的副本」——
/// 副本会让每帧都多一次分配，而画面完全正常，这种性能回归几乎无法靠观察发现。</para>
/// </remarks>
public sealed class ColorSpaceConverterTests
{
    /// <summary>BGRA32 转 RGBA32 时 R 与 B 对调，G 与 A 保持原位。</summary>
    [Fact]
    public void Process_BgraToRgba_SwapsRedAndBlue()
    {
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32);
        var frame = FrameFactory.Create(1, 1, PixelFormat.BGRA32, (_, _) => [0x11, 0x22, 0x33, 0x44]);

        using var result = converter.Process(frame)!;

        result.Format.Should().Be(PixelFormat.RGBA32);
        FrameFactory.Pixel(result, 0, 0).Should().Equal(0x33, 0x22, 0x11, 0x44);
    }

    /// <summary>RGBA32 转 BGRA32 是同一个交换，方向相反。</summary>
    [Fact]
    public void Process_RgbaToBgra_SwapsRedAndBlue()
    {
        var converter = new ColorSpaceConverter(PixelFormat.BGRA32);
        var frame = FrameFactory.Create(1, 1, PixelFormat.RGBA32, (_, _) => [0x11, 0x22, 0x33, 0x44]);

        using var result = converter.Process(frame)!;

        FrameFactory.Pixel(result, 0, 0).Should().Equal(0x33, 0x22, 0x11, 0x44);
    }

    /// <summary>每个像素独立交换，多像素图不错位。</summary>
    [Fact]
    public void Process_MultiplePixels_SwapsEachIndependently()
    {
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32);
        var frame = FrameFactory.Create(
            2,
            2,
            PixelFormat.BGRA32,
            (x, y) => [(byte)(x + 1), (byte)(y + 1), (byte)(x * 10 + y), 0xFF]);

        using var result = converter.Process(frame)!;

        // 源为 BGRA（B=x+1, G=y+1, R=x*10+y），转换后是 RGBA（R, G, B, A）。
        FrameFactory.Pixel(result, 0, 0).Should().Equal(0x00, 0x01, 0x01, 0xFF);
        FrameFactory.Pixel(result, 1, 0).Should().Equal(0x0A, 0x01, 0x02, 0xFF);
        FrameFactory.Pixel(result, 0, 1).Should().Equal(0x01, 0x02, 0x01, 0xFF);
        FrameFactory.Pixel(result, 1, 1).Should().Equal(0x0B, 0x02, 0x02, 0xFF);
    }

    /// <summary>源格式已等于目标格式时原样返回，不做无意义的复制。</summary>
    [Fact]
    public void Process_SameFormat_ReturnsSameFrame()
    {
        var converter = new ColorSpaceConverter(PixelFormat.BGRA32);
        var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>RGB24 不在支持范围内，透传同一个对象。</summary>
    /// <remarks>三字节格式没有 alpha，交换 R/B 需要另一套偏移，当前实现明确不支持。</remarks>
    [Fact]
    public void Process_Rgb24Source_PassesThrough()
    {
        var converter = new ColorSpaceConverter(PixelFormat.BGRA32);
        var frame = FrameFactory.Solid(2, 2, PixelFormat.RGB24, 1, 2, 3);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>平面格式没有可交换的打包像素，透传同一个对象。</summary>
    [Fact]
    public void Process_PlanarFrame_PassesThrough()
    {
        var converter = new ColorSpaceConverter(PixelFormat.BGRA32);
        var resource = new SoftwareFrameResource(2, 2, PixelFormat.YUV420P, 6);
        var frame = new VideoFrame(2, 2, PixelFormat.YUV420P, resource, TimeSpan.Zero, TimeSpan.Zero, true);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>禁用时即使格式支持也透传。</summary>
    [Fact]
    public void Process_Disabled_PassesThrough()
    {
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32) { IsEnabled = false };
        var frame = FrameFactory.Solid(2, 2, PixelFormat.BGRA32, 1, 2, 3);

        converter.Process(frame).Should().BeSameAs(frame);
        frame.Dispose();
    }

    /// <summary>转换后接管旧帧并保留时间戳、时长与关键帧标记。</summary>
    [Fact]
    public void Process_PreservesMetadataAndTakesOwnership()
    {
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32);
        var timestamp = TimeSpan.FromMilliseconds(120);
        var duration = TimeSpan.FromMilliseconds(40);
        var frame = FrameFactory.Create(
            1,
            1,
            PixelFormat.BGRA32,
            (_, _) => [1, 2, 3, 4],
            timestamp,
            duration,
            keyFrame: false);
        var resource = frame.Resource;

        using var result = converter.Process(frame)!;

        result.Timestamp.Should().Be(timestamp);
        result.Duration.Should().Be(duration);
        result.KeyFrame.Should().BeFalse();
        result.Width.Should().Be(1);
        result.Resource.Should().NotBeSameAs(resource);
    }

    /// <summary>默认目标格式为 BGRA32，符合 Windows 侧上屏约定。</summary>
    [Fact]
    public void DefaultTargetFormat_IsBgra32()
    {
        var converter = new ColorSpaceConverter();

        converter.TargetFormat.Should().Be(PixelFormat.BGRA32);
    }

    /// <summary>复位不改变任何状态：转换器无跨帧状态。</summary>
    [Fact]
    public void Reset_KeepsConfiguration()
    {
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32);

        converter.Reset();

        converter.TargetFormat.Should().Be(PixelFormat.RGBA32);
        converter.IsEnabled.Should().BeTrue();
    }
}
