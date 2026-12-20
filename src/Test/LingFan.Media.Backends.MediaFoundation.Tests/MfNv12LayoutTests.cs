using AwesomeAssertions;
using LingFan.Media.Backends.MediaFoundation.Decoders;

namespace LingFan.Media.Backends.MediaFoundation.Tests;

/// <summary>
/// NV12 源布局解析与紧凑拷贝的行为锚定（MF-VD-02）：
/// 行跨度优先取协商属性，缺失时只接受可验证的紧凑布局，不可验证 fail-closed；
/// 逐行拷贝按真实 stride 取行（含孔径裁剪与 UV 偶数列对齐），行填充不得混入目标。
/// 期望值按 NV12 规格独立推导（Y 平面 codedH 行 + UV 交错平面 codedH/2 行，两平面同 stride；
/// UV 平面起点 = stride*codedH），不复制被测实现的算法。
/// </summary>
public sealed class MfNv12LayoutTests
{
    // ---- ResolveStride ----

    /// <summary>协商属性有效（不小于编码宽）时优先采用，即使 buffer 实长是紧凑值。</summary>
    [Fact]
    public void ResolveStride_ValidAttribute_Wins()
    {
        const int codedW = 1920, codedH = 1080;
        MFNv12Layout.ResolveStride(2048, codedW, codedH, 2048L * codedH * 3 / 2).Should().Be(2048);
        MFNv12Layout.ResolveStride(2048, codedW, codedH, (long)codedW * codedH * 3 / 2).Should().Be(2048);
    }

    /// <summary>属性缺失时仅紧凑布局可验证：实长恰为 codedW*codedH*3/2 才接受 stride=编码宽。</summary>
    [Fact]
    public void ResolveStride_MissingAttribute_CompactVerified()
    {
        MFNv12Layout.ResolveStride(0, 640, 360, 640L * 360 * 3 / 2).Should().Be(640);
    }

    /// <summary>属性缺失且实长非紧凑（如带行填充）：布局不可验证，返回 0 交由调用方拒帧。</summary>
    [Fact]
    public void ResolveStride_MissingAttribute_NonCompact_FailsClosed()
    {
        MFNv12Layout.ResolveStride(0, 640, 360, 768L * 360 * 3 / 2).Should().Be(0);
        MFNv12Layout.ResolveStride(0, 640, 360, 640L * 360 * 3 / 2 + 1).Should().Be(0);
    }

    /// <summary>属性为负（UINT32 存 INT32 的 bottom-up）不支持：按缺失回退紧凑验证。</summary>
    [Fact]
    public void ResolveStride_NegativeAttribute_TreatedAsMissing()
    {
        int bottomUp = unchecked((int)0xFFFFFF00);
        MFNv12Layout.ResolveStride(bottomUp, 640, 360, 640L * 360 * 3 / 2).Should().Be(640);
        MFNv12Layout.ResolveStride(bottomUp, 640, 360, 768L * 360 * 3 / 2).Should().Be(0);
    }

    /// <summary>属性小于编码宽非法：按缺失回退紧凑验证。</summary>
    [Fact]
    public void ResolveStride_AttributeBelowCodedWidth_TreatedAsMissing()
    {
        MFNv12Layout.ResolveStride(320, 640, 360, 640L * 360 * 3 / 2).Should().Be(640);
    }

    /// <summary>编码尺寸非法：不可解析。</summary>
    [Fact]
    public void ResolveStride_InvalidDimensions_ReturnsZero()
    {
        MFNv12Layout.ResolveStride(768, 0, 480, 1000).Should().Be(0);
        MFNv12Layout.ResolveStride(768, 720, 0, 1000).Should().Be(0);
    }

    // ---- TryCopyToCompact ----

    /// <summary>带行填充的源（stride&gt;编码宽）无裁剪：逐行去填充，像素与填充字节不得混入。</summary>
    [Fact]
    public void Copy_PaddedStride_NoCrop_PixelsExact()
    {
        const int codedW = 720, codedH = 480, stride = 768;
        var src = BuildSource(codedW, codedH, stride);
        var dst = new byte[codedW * codedH * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, codedW, codedH, 0, 0, dst)
            .Should().BeTrue();
        AssertCompact(dst, codedW, codedH, 0, 0);
    }

    /// <summary>带行填充 + 孔径裁剪：显示窗口内每像素等于源 (行+偏移, 列+偏移) 的规格值。</summary>
    [Fact]
    public void Copy_PaddedStride_ApertureCrop_PixelsExact()
    {
        const int codedW = 720, codedH = 480, stride = 768;
        const int dispW = 700, dispH = 460, offX = 10, offY = 12;
        var src = BuildSource(codedW, codedH, stride);
        var dst = new byte[dispW * dispH * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, dispW, dispH, offX, offY, dst)
            .Should().BeTrue();
        AssertCompact(dst, dispW, dispH, offX, offY);
    }

    /// <summary>奇数 X 偏移：Y 按奇数偏移取列，UV 列偏移向下取偶（一对 UV 覆盖 2 列 Y）。</summary>
    [Fact]
    public void Copy_OddOffsetX_UvColumnAlignsEven()
    {
        const int codedW = 720, codedH = 480, stride = 768;
        const int dispW = 700, dispH = 460, offX = 7, offY = 4;
        var src = BuildSource(codedW, codedH, stride);
        var dst = new byte[dispW * dispH * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, dispW, dispH, offX, offY, dst)
            .Should().BeTrue();
        AssertCompact(dst, dispW, dispH, offX, offY);
    }

    /// <summary>紧凑布局无裁剪（热路径快路径）：与规格逐像素一致。</summary>
    [Fact]
    public void Copy_CompactNoCrop_PixelsExact()
    {
        const int codedW = 640, codedH = 360;
        var src = BuildSource(codedW, codedH, codedW);
        var dst = new byte[codedW * codedH * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, codedW, codedW, codedH, codedW, codedH, 0, 0, dst)
            .Should().BeTrue();
        AssertCompact(dst, codedW, codedH, 0, 0);
    }

    /// <summary>源缓冲不足以承载声明布局（差一字节）：fail-closed。</summary>
    [Fact]
    public void Copy_SourceTooShort_FailsClosed()
    {
        const int codedW = 720, codedH = 480, stride = 768;
        var src = new byte[stride * codedH * 3 / 2 - 1];
        var dst = new byte[codedW * codedH * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, codedW, codedH, 0, 0, dst)
            .Should().BeFalse();
    }

    /// <summary>目标长度与紧凑显示布局不符：fail-closed。</summary>
    [Fact]
    public void Copy_DestinationWrongSize_FailsClosed()
    {
        const int codedW = 720, codedH = 480, stride = 768;
        var src = BuildSource(codedW, codedH, stride);
        var dst = new byte[codedW * codedH * 3 / 2 + 1];

        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, codedW, codedH, 0, 0, dst)
            .Should().BeFalse();
    }

    /// <summary>孔径偏移越界（偏移+显示宽超出编码宽）：fail-closed。</summary>
    [Fact]
    public void Copy_OffsetOutOfRange_FailsClosed()
    {
        const int codedW = 720, codedH = 480, stride = 768;
        var src = BuildSource(codedW, codedH, stride);
        var dst = new byte[700 * 460 * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, 700, 460, 21, 0, dst)
            .Should().BeFalse();
        MFNv12Layout.TryCopyToCompact(src, stride, codedW, codedH, 700, 460, 0, 21, dst)
            .Should().BeFalse();
    }

    /// <summary>stride 小于编码宽 / 显示尺寸大于编码尺寸：非法参数 fail-closed。</summary>
    [Fact]
    public void Copy_InvalidLayoutParameters_FailClosed()
    {
        const int codedW = 720, codedH = 480;
        var src = BuildSource(codedW, codedH, 768);
        var dst = new byte[codedW * codedH * 3 / 2];

        MFNv12Layout.TryCopyToCompact(src, 700, codedW, codedH, codedW, codedH, 0, 0, dst)
            .Should().BeFalse();
        MFNv12Layout.TryCopyToCompact(src, 768, codedW, codedH, codedW + 2, codedH, 0, 0,
                new byte[(codedW + 2) * codedH * 3 / 2])
            .Should().BeFalse();
    }

    // ---- 规格独立的图案与校验 ----

    private static byte YPattern(int row, int col) => (byte)((row * 7 + col * 3) & 0xFF);
    private static byte UvPattern(int row, int col) => (byte)((row * 5 + col * 11 + 128) & 0xFF);

    /// <summary>按 NV12 规格构造源：两平面同 stride，行填充填 0xEE（不得混入目标）。</summary>
    private static byte[] BuildSource(int codedW, int codedH, int stride)
    {
        var src = new byte[stride * codedH * 3 / 2];
        Array.Fill(src, (byte)0xEE);
        for (int r = 0; r < codedH; r++)
            for (int c = 0; c < codedW; c++)
                src[r * stride + c] = YPattern(r, c);
        int uvBase = stride * codedH;
        for (int r = 0; r < codedH / 2; r++)
            for (int c = 0; c < codedW; c++)
                src[uvBase + r * stride + c] = UvPattern(r, c);
        return src;
    }

    /// <summary>逐字节校验紧凑目标：期望值直接由规格索引算术推导（源行=显示行+偏移）。</summary>
    private static void AssertCompact(byte[] dst, int dispW, int dispH, int offX, int offY)
    {
        dst.Length.Should().Be(dispW * dispH * 3 / 2);
        int mismatches = 0;
        string? first = null;

        void Check(int index, byte expected, string plane, int r, int c)
        {
            if (dst[index] == expected) return;
            mismatches++;
            first ??= $"{plane}({r},{c}): 期望 {expected} 实得 {dst[index]}";
        }

        for (int r = 0; r < dispH; r++)
            for (int c = 0; c < dispW; c++)
                Check(r * dispW + c, YPattern(offY + r, offX + c), "Y", r, c);

        // UV 列偏移向下取偶、行偏移折半（4:2:0 色度采样规格）。
        int uvOffX = offX & ~1;
        int uvOffY = offY / 2;
        int uvBase = dispW * dispH;
        for (int r = 0; r < dispH / 2; r++)
            for (int c = 0; c < dispW; c++)
                Check(uvBase + r * dispW + c, UvPattern(uvOffY + r, uvOffX + c), "UV", r, c);

        mismatches.Should().Be(0, first ?? "逐像素与规格一致");
    }
}
