using AwesomeAssertions;

namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>
/// OpenGL 渲染器软件光栅像素断言：合成帧经 Xvfb + Mesa llvmpipe 真实上屏，
/// X11 回读像素验证色彩换算、通道序、letterbox 与 Clear。
/// 期望值来自 BT.601 全范围（JFIF）规格的独立参考点，不从被测实现反推。
/// </summary>
public sealed class SoftwareRasterPresentTests
{
    // 8-bit 量化 + 着色器浮点精度的容差；U/V 互换或通道序错误产生的偏差远大于此。
    private const int YuvTolerance = 3;
    private const int RgbTolerance = 1;
    private const int BlackTolerance = 2;

    /// <summary>
    /// BT.601 全范围参考点（规格推导）：原色按 BT.601 全范围编码取整后的 Y/U/V，
    /// 解码期望值为对应原色（量化误差 ±3 内）。
    /// 红 (255,0,0) -> Y=76,U=85,V=255 -> (254,0,0)；蓝 (0,0,255) -> Y=29,U=255,V=107 -> (0,0,254)。
    /// 消色差点 U=V=128 时 RGB 各通道等于 Y。
    /// </summary>
    public static TheoryData<byte, byte, byte, int, int, int> YuvReferencePoints => new()
    {
        { 255, 128, 128, 255, 255, 255 },
        { 128, 128, 128, 128, 128, 128 },
        { 76, 85, 255, 254, 0, 0 },
        { 29, 255, 107, 0, 0, 254 },
    };

    [Fact]
    public async Task Present_Bgra32Solid_ShowsExactColor()
    {
        await using var fixture = await SoftwareRasterFixture.CreateAsync(640, 360, TestContext.Current.CancellationToken);
        using var frame = SyntheticFrames.SolidBgra32(640, 360, b: 30, g: 144, r: 255);

        fixture.Present(frame);

        var (r, g, b) = fixture.ReadPixel(320, 180);
        r.Should().BeInRange(255 - RgbTolerance, 255 + RgbTolerance);
        g.Should().BeInRange(144 - RgbTolerance, 144 + RgbTolerance);
        b.Should().BeInRange(30 - RgbTolerance, 30 + RgbTolerance);
    }

    [Theory]
    [MemberData(nameof(YuvReferencePoints))]
    public async Task Present_Yuv420pUniform_MatchesBt601FullRangeReference(
        byte y, byte u, byte v, int expectedR, int expectedG, int expectedB)
    {
        await using var fixture = await SoftwareRasterFixture.CreateAsync(640, 360, TestContext.Current.CancellationToken);
        using var frame = SyntheticFrames.UniformYuv420p(640, 360, y, u, v);

        fixture.Present(frame);

        var (r, g, b) = fixture.ReadPixel(320, 180);
        r.Should().BeInRange(expectedR - YuvTolerance, expectedR + YuvTolerance);
        g.Should().BeInRange(expectedG - YuvTolerance, expectedG + YuvTolerance);
        b.Should().BeInRange(expectedB - YuvTolerance, expectedB + YuvTolerance);
    }

    [Fact]
    public async Task Present_Nv12White_ShowsWhite()
    {
        await using var fixture = await SoftwareRasterFixture.CreateAsync(640, 360, TestContext.Current.CancellationToken);
        using var frame = SyntheticFrames.UniformNv12(640, 360, y: 255, u: 128, v: 128);

        fixture.Present(frame);

        var (r, g, b) = fixture.ReadPixel(320, 180);
        r.Should().BeInRange(255 - YuvTolerance, 255);
        g.Should().BeInRange(255 - YuvTolerance, 255);
        b.Should().BeInRange(255 - YuvTolerance, 255);
    }

    [Fact]
    public async Task Present_UniformScale_LetterboxBarsBlackContentColored()
    {
        // 16:9 帧进 4:3 窗口：Uniform 保持比例居中，上下各 60px 黑边。
        await using var fixture = await SoftwareRasterFixture.CreateAsync(640, 480, TestContext.Current.CancellationToken);
        using var frame = SyntheticFrames.SolidBgra32(640, 360, b: 0, g: 140, r: 255);

        fixture.Present(frame);

        var top = fixture.ReadPixel(320, 10);
        var center = fixture.ReadPixel(320, 240);
        var bottom = fixture.ReadPixel(320, 470);

        top.R.Should().BeLessThanOrEqualTo(BlackTolerance);
        top.G.Should().BeLessThanOrEqualTo(BlackTolerance);
        top.B.Should().BeLessThanOrEqualTo(BlackTolerance);
        bottom.R.Should().BeLessThanOrEqualTo(BlackTolerance);
        bottom.G.Should().BeLessThanOrEqualTo(BlackTolerance);
        bottom.B.Should().BeLessThanOrEqualTo(BlackTolerance);

        center.R.Should().BeInRange(255 - RgbTolerance, 255);
        center.G.Should().BeInRange(140 - RgbTolerance, 140 + RgbTolerance);
        center.B.Should().BeLessThanOrEqualTo(RgbTolerance);
    }

    [Fact]
    public async Task Clear_AfterPresent_ShowsBlack()
    {
        await using var fixture = await SoftwareRasterFixture.CreateAsync(640, 360, TestContext.Current.CancellationToken);
        using (var frame = SyntheticFrames.UniformYuv420p(640, 360, 255, 128, 128))
            fixture.Present(frame);

        fixture.Clear();

        var (r, g, b) = fixture.ReadPixel(320, 180);
        r.Should().BeLessThanOrEqualTo(BlackTolerance);
        g.Should().BeLessThanOrEqualTo(BlackTolerance);
        b.Should().BeLessThanOrEqualTo(BlackTolerance);
    }
}
