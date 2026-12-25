using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video.Processors;
using LingFan.Media.Video.Tests.Fakes;

namespace LingFan.Media.Video.Tests.Processors;

/// <summary>
/// <see cref="FrameUtil"/> 的像素格式判定与打包软件帧识别。
/// </summary>
/// <remarks>
/// <para>这是所有处理器共同的前提：判定错的直接后果是处理器对不认识的资源
/// 「静默透传」，表现为画面没有按配置缩放而无人报错。
/// 用例因此对每种像素格式单独钉一条，并覆盖「资源不是软件帧」这条最容易被忽略的分支。</para>
/// <para>未知格式返回 0 而不是 4：0 是「不可处理」的哨兵，处理器据此跳过；
/// 若返回 4，未知格式会被当成 4 字节打包帧去访问越界。</para>
/// </remarks>
public sealed class FrameUtilTests
{
    /// <summary>四种已知打包格式的每像素字节数。</summary>
    [Theory]
    [InlineData(PixelFormat.BGRA32, 4)]
    [InlineData(PixelFormat.RGBA32, 4)]
    [InlineData(PixelFormat.RGB24, 3)]
    public void BytesPerPixel_PackedFormats_ReturnsWidth(PixelFormat format, int expected)
    {
        FrameUtil.BytesPerPixel(format).Should().Be(expected);
    }

    /// <summary>平面格式与未知格式返回 0，表示不可当作打包帧处理。</summary>
    [Theory]
    [InlineData(PixelFormat.YUV420P)]
    [InlineData(PixelFormat.NV12)]
    [InlineData(PixelFormat.P010)]
    public void BytesPerPixel_PlanarFormats_ReturnsZero(PixelFormat format)
    {
        FrameUtil.BytesPerPixel(format).Should().Be(0);
    }

    /// <summary>打包软件帧被识别并给出字节数与资源引用。</summary>
    [Fact]
    public void TryGetPackedSoftware_PackedFrame_ReturnsTrueWithBpp()
    {
        using var frame = FrameFactory.Solid(4, 4, PixelFormat.BGRA32, 1, 2, 3);

        bool ok = FrameUtil.TryGetPackedSoftware(frame, out var resource, out int bpp);

        ok.Should().BeTrue();
        bpp.Should().Be(4);
        resource.Should().BeSameAs((SoftwareFrameResource)frame.Resource!);
    }

    /// <summary>RGB24 帧被识别，字节数为 3。</summary>
    [Fact]
    public void TryGetPackedSoftware_Rgb24Frame_ReturnsThreeBytesPerPixel()
    {
        using var frame = FrameFactory.Solid(3, 2, PixelFormat.RGB24, 10, 20, 30);

        bool ok = FrameUtil.TryGetPackedSoftware(frame, out _, out int bpp);

        ok.Should().BeTrue();
        bpp.Should().Be(3);
    }

    /// <summary>无资源的帧被拒绝，并给出中性输出值。</summary>
    /// <remarks>输出参数必须有确定值，调用方在失败分支也会读到它们。</remarks>
    [Fact]
    public void TryGetPackedSoftware_NoResource_ReturnsFalseWithZeroBpp()
    {
        using var frame = new VideoFrame();

        bool ok = FrameUtil.TryGetPackedSoftware(frame, out var resource, out int bpp);

        ok.Should().BeFalse();
        bpp.Should().Be(0);
        resource.Should().BeNull();
    }

    /// <summary>平面格式的软件帧被拒绝：有资源但格式不可打包访问。</summary>
    [Fact]
    public void TryGetPackedSoftware_PlanarSoftwareFrame_ReturnsFalse()
    {
        var resource = new SoftwareFrameResource(4, 4, PixelFormat.YUV420P, 24);
        using var frame = new VideoFrame(4, 4, PixelFormat.YUV420P, resource, TimeSpan.Zero, TimeSpan.Zero, true);

        bool ok = FrameUtil.TryGetPackedSoftware(frame, out _, out int bpp);

        ok.Should().BeFalse();
        bpp.Should().Be(0);
    }

    /// <summary>非 SoftwareFrameResource 子类的只读软件资源同样被处理器接收，不再静默透传。</summary>
    [Fact]
    public void ReadOnlySoftwareResource_ConvertedByColorSpaceProcessor()
    {
        var resource = new ReadOnlySoftwareResource();
        var frame = new VideoFrame(2, 2, PixelFormat.BGRA32, resource,
            TimeSpan.Zero, TimeSpan.Zero, false,
            new VideoColorInfo(ColorStandard.Bt709, ColorRange.Limited, ColorTransfer.SdrVideo), 90);
        var converter = new ColorSpaceConverter(PixelFormat.RGBA32);

        using var result = converter.Process(frame);

        result.Should().NotBeNull();
        result.Should().NotBeSameAs(frame, "只读软件资源不得走非打包透传分支");
        result!.Format.Should().Be(PixelFormat.RGBA32);
        result.ColorInfo.Should().Be(frame.ColorInfo);
        result.RotationDegrees.Should().Be(90);
        frame.IsDisposed.Should().BeTrue("处理器按所有权转移契约释放输入帧");
    }

    private sealed class ReadOnlySoftwareResource : ISoftwareFrameResource
    {
        private readonly byte[] _pixels = new byte[16];

        public int Width => 2;
        public int Height => 2;
        public PixelFormat Format => PixelFormat.BGRA32;
        public ReadOnlyMemory<byte> ReadOnlyData => _pixels;
        public VideoColorInfo? ColorInfo => null;
        public int Stride => 8;
        public void Dispose() { }
    }
}
