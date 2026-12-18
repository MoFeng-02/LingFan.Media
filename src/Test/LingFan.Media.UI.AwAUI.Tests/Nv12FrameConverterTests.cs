using AwAUI;
using AwAUI.Graphics;
using LingFan.Media.Abstractions;
using LingFan.Media.UI.AwAUI;
using MediaPixelFormat = LingFan.Media.Abstractions.PixelFormat;

namespace LingFan.Media.UI.AwAUI.Tests;

// NV12→RGBA8888 转换策略判据：期望值由 BT.601 有限范围（Y 16~235、Cb/Cr 128 为中心）的标准矩阵
// 手算为常量，不复述实现；布局用例覆盖 stride 填充与奇数高度（UV 平面向上取整）。
// 红的时候说明像素矩阵/uint 舍入/行步长或 UV 行索引错误，设备上表现为偏色、斜纹或越界读。
public class Nv12FrameConverterTests
{
    private sealed class NoopOwner : IDisposable
    {
        public void Dispose() { }
    }

    private static VideoFrame MakeFrame(int width, int height, byte[] data, MediaPixelFormat format = MediaPixelFormat.NV12, int stride = 0)
    {
        var memory = new Memory<byte>(data);
        var resource = stride > 0
            ? new SoftwareFrameResource(width, height, format, memory, stride, new NoopOwner())
            : new SoftwareFrameResource(width, height, format, memory);
        return new VideoFrame(width, height, format, resource, TimeSpan.Zero, TimeSpan.Zero, true);
    }

    private static Bitmap NewBitmap(int width, int height) => new(new PixelSize(width, height));

    private static (byte R, byte G, byte B, byte A) Pixel(Bitmap bitmap, int x, int y)
    {
        var p = bitmap.GetRow(y).Slice(x * 4, 4);
        return (p[0], p[1], p[2], p[3]);
    }

    [Fact]
    public void TryConvert_GrayAndRedChromaGrid_WritesExpectedRgbaAndAlpha()
    {
        // 4x2：Y 行 0=[16,235,126,81]，行 1=[81,16,126,235]；UV 对 0=(128,128) 灰、对 1=(90,240) 红。
        byte[] nv12 =
        [
            16, 235, 126, 81,
            81, 16, 126, 235,
            128, 128, 90, 240,
        ];
        using var frame = MakeFrame(4, 2, nv12);
        using var bitmap = NewBitmap(4, 2);
        long versionBefore = bitmap.Version;

        bool ok = Nv12FrameConverter.TryConvert(frame, bitmap);

        ok.Should().BeTrue();
        bitmap.Version.Should().Be(versionBefore + 1);
        Pixel(bitmap, 0, 0).Should().Be((0, 0, 0, 255));
        Pixel(bitmap, 1, 0).Should().Be((255, 255, 255, 255));
        Pixel(bitmap, 2, 0).Should().Be((255, 52, 51, 255));
        Pixel(bitmap, 3, 0).Should().Be((255, 0, 0, 255));
        Pixel(bitmap, 0, 1).Should().Be((76, 76, 76, 255));
        Pixel(bitmap, 1, 1).Should().Be((0, 0, 0, 255));
        Pixel(bitmap, 2, 1).Should().Be((255, 52, 51, 255));
        Pixel(bitmap, 3, 1).Should().Be((255, 179, 178, 255));
    }

    [Fact]
    public void TryConvert_PaddedStrideAndOddHeight_ReadsPerStrideAndCeilHalfUvRows()
    {
        // 2x3，stride=4：每行含 2 字节 0xFF 填充；UV 平面高度 = ceil(3/2)=2 行。单色灰阶便于判读。
        byte[] nv12 =
        [
            235, 16, 255, 255,
            81, 126, 255, 255,
            16, 235, 255, 255,
            128, 128, 255, 255,
            128, 128, 255, 255,
        ];
        using var frame = MakeFrame(2, 3, nv12, stride: 4);
        using var bitmap = NewBitmap(2, 3);

        bool ok = Nv12FrameConverter.TryConvert(frame, bitmap);

        ok.Should().BeTrue();
        Pixel(bitmap, 0, 0).Should().Be((255, 255, 255, 255));
        Pixel(bitmap, 1, 0).Should().Be((0, 0, 0, 255));
        Pixel(bitmap, 0, 1).Should().Be((76, 76, 76, 255));
        Pixel(bitmap, 1, 1).Should().Be((128, 128, 128, 255));
        Pixel(bitmap, 0, 2).Should().Be((0, 0, 0, 255));
        Pixel(bitmap, 1, 2).Should().Be((255, 255, 255, 255));
    }

    [Fact]
    public void TryConvert_TruncatedStrideLayout_ReturnsFalseAndLeavesDestinationUntouched()
    {
        // stride=4 的 2x2 NV12 需要 4*2 + 4*1 = 12 字节，仅给 11 字节。
        using var frame = MakeFrame(2, 2, new byte[11], stride: 4);
        using var bitmap = NewBitmap(2, 2);
        var original = Pixel(bitmap, 0, 0);
        long versionBefore = bitmap.Version;

        bool ok = Nv12FrameConverter.TryConvert(frame, bitmap);

        ok.Should().BeFalse();
        bitmap.Version.Should().Be(versionBefore);
        Pixel(bitmap, 0, 0).Should().Be(original);
    }

    [Fact]
    public void TryConvert_NonNv12Frame_ReturnsFalse()
    {
        using var frame = MakeFrame(2, 2, new byte[16], MediaPixelFormat.RGBA32);
        using var bitmap = NewBitmap(2, 2);

        bool ok = Nv12FrameConverter.TryConvert(frame, bitmap);

        ok.Should().BeFalse();
    }

    [Fact]
    public void TryConvert_DestinationSizeMismatch_ReturnsFalseAndKeepsVersion()
    {
        using var frame = MakeFrame(2, 2, new byte[6]);
        using var bitmap = NewBitmap(4, 2);
        long versionBefore = bitmap.Version;

        bool ok = Nv12FrameConverter.TryConvert(frame, bitmap);

        ok.Should().BeFalse();
        bitmap.Version.Should().Be(versionBefore);
    }

    [Fact]
    public void TryConvert_DestinationBgraFormat_ReturnsFalse()
    {
        using var frame = MakeFrame(2, 2, new byte[6]);
        using var bitmap = new Bitmap(new PixelSize(2, 2), global::AwAUI.Graphics.PixelFormat.Bgra8888);

        bool ok = Nv12FrameConverter.TryConvert(frame, bitmap);

        ok.Should().BeFalse();
    }
}
