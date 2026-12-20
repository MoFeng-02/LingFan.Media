using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.Shared.Viewport;

namespace LingFan.Media.Renderers.Shared.Tests;

/// <summary>
/// 宽高比视口数学测试：Fill/Uniform/UniformToFill 的目标矩形语义与边界。
/// </summary>
/// <remarks>
/// <para>Uniform 必须完整落在目标内且居中（信箱）；UniformToFill 必须覆盖目标且居中（溢出裁中心）；
/// Fill 恒为整目标；源尺寸非正时退回整目标。这些是各渲染器共用的判定，锚定单一真源。</para>
/// </remarks>
public sealed class AspectRatioViewportTests
{
    private static (int X, int Y, int W, int H) Rect(int srcW, int srcH, int dstW, int dstH, AspectRatioMode mode)
    {
        AspectRatioViewport.ComputeDestRect(srcW, srcH, dstW, dstH, mode, out int x, out int y, out int w, out int h);
        return (x, y, w, h);
    }

    [Theory]
    // 等比放大：恰好铺满
    [InlineData(640, 360, 1280, 720, AspectRatioMode.Uniform, 0, 0, 1280, 720)]
    // 横屏源进偏方目标：上下留黑边
    [InlineData(1920, 1080, 640, 480, AspectRatioMode.Uniform, 0, 60, 640, 360)]
    // 竖屏源进偏横目标：左右留黑边
    [InlineData(1080, 1920, 640, 480, AspectRatioMode.Uniform, 185, 0, 270, 480)]
    // UniformToFill：覆盖目标、横向溢出裁中心（x 为负）
    [InlineData(1920, 1080, 640, 480, AspectRatioMode.UniformToFill, -106, 0, 853, 480)]
    // Fill：拉伸整目标
    [InlineData(1920, 1080, 640, 480, AspectRatioMode.Fill, 0, 0, 640, 480)]
    // 源宽非正：退回整目标
    [InlineData(0, 100, 640, 480, AspectRatioMode.Uniform, 0, 0, 640, 480)]
    // 源高非正：退回整目标
    [InlineData(100, 0, 640, 480, AspectRatioMode.UniformToFill, 0, 0, 640, 480)]
    public void ComputeDestRect_KnownCases(int srcW, int srcH, int dstW, int dstH, AspectRatioMode mode,
        int expectedX, int expectedY, int expectedW, int expectedH)
    {
        Rect(srcW, srcH, dstW, dstH, mode).Should().Be((expectedX, expectedY, expectedW, expectedH));
    }

    /// <summary>Uniform 在任意尺寸组合下都完整落在目标内且居中。</summary>
    [Fact]
    public void Uniform_AlwaysFitsWithinDestAndCentered()
    {
        int[] sizes = { 1, 7, 360, 480, 720, 1080, 1920, 3840 };
        foreach (int srcW in sizes)
        foreach (int srcH in sizes)
        foreach (int dstW in new[] { 640, 1000, 1920 })
        foreach (int dstH in new[] { 480, 1000, 1080 })
        {
            var (x, y, w, h) = Rect(srcW, srcH, dstW, dstH, AspectRatioMode.Uniform);
            w.Should().BeLessThanOrEqualTo(dstW);
            h.Should().BeLessThanOrEqualTo(dstH);
            x.Should().BeGreaterThanOrEqualTo(0);
            y.Should().BeGreaterThanOrEqualTo(0);
            x.Should().Be((dstW - w) / 2);
            y.Should().Be((dstH - h) / 2);
        }
    }

    /// <summary>UniformToFill 在任意尺寸组合下都覆盖目标且居中。</summary>
    [Fact]
    public void UniformToFill_AlwaysCoversDestAndCentered()
    {
        int[] sizes = { 1, 7, 360, 480, 720, 1080, 1920, 3840 };
        foreach (int srcW in sizes)
        foreach (int srcH in sizes)
        foreach (int dstW in new[] { 640, 1000, 1920 })
        foreach (int dstH in new[] { 480, 1000, 1080 })
        {
            var (x, y, w, h) = Rect(srcW, srcH, dstW, dstH, AspectRatioMode.UniformToFill);
            w.Should().BeGreaterThanOrEqualTo(dstW);
            h.Should().BeGreaterThanOrEqualTo(dstH);
            x.Should().Be((dstW - w) / 2);
            y.Should().Be((dstH - h) / 2);
        }
    }

    /// <summary>Fill 与源尺寸无关，恒为整目标。</summary>
    [Fact]
    public void Fill_AlwaysReturnsFullDest()
    {
        Rect(1920, 1080, 800, 600, AspectRatioMode.Fill).Should().Be((0, 0, 800, 600));
        Rect(1, 1, 800, 600, AspectRatioMode.Fill).Should().Be((0, 0, 800, 600));
    }
}