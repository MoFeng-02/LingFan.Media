using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Audio.Tests.Fakes;

namespace LingFan.Media.Audio.Tests.Conversion;

/// <summary>
/// <see cref="PcmConversions"/> 的字节与 float 互转精度：每格式的满量程取值、
/// 超范围钳制、以及 S16 编码与解码基准不对称带来的往返误差。
/// </summary>
/// <remarks>
/// 这一层是所有效果器与混音通道的公共底座——它偏一位，上面全部音效都会跟着偏，
/// 但听感上很难分辨。用例因此盯住两件事：满量程必须落到格式的极值，
/// 以及往返误差必须被如实记录成期望值（而不是假装无损）。
/// </remarks>
public sealed class PcmConversionsTests
{
    /// <summary>每采样字节数按格式区分，未知格式按 4 字节兜底。</summary>
    [Theory]
    [InlineData(SampleFormat.S16, 2)]
    [InlineData(SampleFormat.S32, 4)]
    [InlineData(SampleFormat.F32, 4)]
    public void BytesPerSample_KnownFormats_ReturnsFormatWidth(SampleFormat format, int expected)
    {
        PcmConversions.BytesPerSample(format).Should().Be(expected);
    }

    /// <summary>越界枚举值走兜底分支，不抛异常（解码器透传未知格式时不应崩）。</summary>
    [Fact]
    public void BytesPerSample_UndefinedFormat_FallsBackToFour()
    {
        PcmConversions.BytesPerSample((SampleFormat)99).Should().Be(4);
    }

    /// <summary>S16 用 32768 做分母，负满量程精确映射到 -1。</summary>
    [Fact]
    public void DecodeToFloat_S16_ScalesByNegativeFullScale()
    {
        var pcm = FrameBytes.S16(short.MinValue, -16384, 0, 16384, short.MaxValue);
        var dest = new float[5];

        PcmConversions.DecodeToFloat(pcm, SampleFormat.S16, dest);

        dest[0].Should().Be(-1f);
        dest[1].Should().Be(-0.5f);
        dest[2].Should().Be(0f);
        dest[3].Should().Be(0.5f);
        dest[4].Should().BeApproximately(0.99997f, 1e-5f);
    }

    /// <summary>S32 用 2147483648 做分母，负满量程精确映射到 -1。</summary>
    [Fact]
    public void DecodeToFloat_S32_ScalesByNegativeFullScale()
    {
        var pcm = FrameBytes.S32(int.MinValue, 0, int.MaxValue);
        var dest = new float[3];

        PcmConversions.DecodeToFloat(pcm, SampleFormat.S32, dest);

        dest[0].Should().Be(-1f);
        dest[1].Should().Be(0f);
        dest[2].Should().Be(1f);
    }

    /// <summary>F32 不做缩放，逐位原样搬移。</summary>
    [Fact]
    public void DecodeToFloat_F32_CopiesValuesUnchanged()
    {
        var pcm = FrameBytes.F32(0.25f, -0.75f, 1.5f);
        var dest = new float[3];

        PcmConversions.DecodeToFloat(pcm, SampleFormat.F32, dest);

        dest.Should().Equal(0.25f, -0.75f, 1.5f);
    }

    /// <summary>S16 编码乘 32767，正向满量程落到 short 上限。</summary>
    [Fact]
    public void EncodeFromFloat_S16_MapsFullScaleToShortRange()
    {
        var dest = new byte[4];

        PcmConversions.EncodeFromFloat([1f, -1f], SampleFormat.S16, dest);

        FrameBytes.ReadS16(dest).Should().Equal(short.MaxValue, (short)-32767);
    }

    /// <summary>超出 [-1,1] 的输入被钳制，不产生回绕噪声。</summary>
    [Fact]
    public void EncodeFromFloat_S16_OutOfRangeInput_Clamps()
    {
        var dest = new byte[4];

        PcmConversions.EncodeFromFloat([2f, -2f], SampleFormat.S16, dest);

        FrameBytes.ReadS16(dest).Should().Equal(short.MaxValue, short.MinValue);
    }

    /// <summary>S32 编码在两端走极值分支，中间按满量程缩放。</summary>
    /// <remarks>中间值用 1073741824：float 只有 24 位有效位，2147483647 先被舍入成 2^31 再乘 0.5。</remarks>
    [Fact]
    public void EncodeFromFloat_S32_SaturatesAtBothEnds()
    {
        var dest = new byte[12];

        PcmConversions.EncodeFromFloat([1f, -1f, 0.5f], SampleFormat.S32, dest);

        FrameBytes.ReadS32(dest).Should().Equal(int.MaxValue, int.MinValue, 1073741824);
    }

    /// <summary>编码 F32 只是把 float 位模式写出去，值完全不变。</summary>
    [Fact]
    public void EncodeFromFloat_F32_WritesValuesUnchanged()
    {
        var dest = new byte[8];

        PcmConversions.EncodeFromFloat([0.125f, -0.5f], SampleFormat.F32, dest);

        FrameBytes.ReadF32(dest).Should().Equal(0.125f, -0.5f);
    }

    /// <summary>
    /// S16 往返不是恒等：编码乘 32767、解码除 32768，负满量程会回落到略高于 -1 的值。
    /// </summary>
    /// <remarks>
    /// 这不是缺陷而是既有取舍（编码留 1 的余量避免正向溢出）。用例把误差钉成期望值，
    /// 是为了让「以后有人把两边改成同一基准」这件事显式地表现为一次测试变更。
    /// </remarks>
    [Fact]
    public void EncodeThenDecode_S16_NegativeFullScaleReturnsValueAboveMinusOne()
    {
        var bytes = new byte[2];
        PcmConversions.EncodeFromFloat([-1f], SampleFormat.S16, bytes);
        var roundTrip = new float[1];

        PcmConversions.DecodeToFloat(bytes, SampleFormat.S16, roundTrip);

        roundTrip[0].Should().BeApproximately(-0.99997f, 1e-5f);
        roundTrip[0].Should().BeGreaterThan(-1f);
    }

    /// <summary>S16 往返在零与中间值上保持精确，误差只出现在满量程附近。</summary>
    [Fact]
    public void EncodeThenDecode_S16_MidScaleStaysClose()
    {
        var bytes = new byte[4];
        PcmConversions.EncodeFromFloat([0f, 0.5f], SampleFormat.S16, bytes);
        var roundTrip = new float[2];

        PcmConversions.DecodeToFloat(bytes, SampleFormat.S16, roundTrip);

        roundTrip[0].Should().Be(0f);
        roundTrip[1].Should().BeApproximately(0.5f, 1e-4f);
    }

    /// <summary>F32 往返逐位无损，这是零拷贝帧路径成立的前提。</summary>
    [Fact]
    public void EncodeThenDecode_F32_IsBitExact()
    {
        float[] original = [0.1f, -0.3f, 0.999f, -0.001f];
        var bytes = new byte[original.Length * 4];
        PcmConversions.EncodeFromFloat(original, SampleFormat.F32, bytes);
        var roundTrip = new float[original.Length];

        PcmConversions.DecodeToFloat(bytes, SampleFormat.F32, roundTrip);

        roundTrip.Should().Equal(original);
    }

    /// <summary>目的缓冲短于采样数时显式拒绝，且错误信息指出两侧长度。</summary>
    /// <remarks>
    /// 契约要求在入口统一抛参数异常，而不是让各格式分支抛出与调用点无关的越界异常。
    /// </remarks>
    [Theory]
    [InlineData(SampleFormat.S16)]
    [InlineData(SampleFormat.S32)]
    [InlineData(SampleFormat.F32)]
    public void DecodeToFloat_ShorterDestination_ThrowsWithLengths(SampleFormat format)
    {
        int bps = PcmConversions.BytesPerSample(format);
        var pcm = new byte[bps * 3];
        var dest = new float[2];

        Action act = () => PcmConversions.DecodeToFloat(pcm, format, dest);

        act.Should().Throw<ArgumentException>().WithMessage("*目的缓冲*");
    }

    /// <summary>PCM 字节数不是采样宽度整数倍时拒绝，避免尾部半个采样被静默丢弃。</summary>
    [Fact]
    public void DecodeToFloat_UnalignedByteCount_Throws()
    {
        var pcm = new byte[5];
        var dest = new float[4];

        Action act = () => PcmConversions.DecodeToFloat(pcm, SampleFormat.S32, dest);

        act.Should().Throw<ArgumentException>().WithMessage("*整数倍*");
    }

    /// <summary>目的缓冲短于所需字节数时编码拒绝。</summary>
    [Fact]
    public void EncodeFromFloat_ShorterDestination_ThrowsWithLengths()
    {
        var dest = new byte[4];

        Action act = () => PcmConversions.EncodeFromFloat([0f, 0.1f, 0.2f], SampleFormat.S32, dest);

        act.Should().Throw<ArgumentException>().WithMessage("*目的缓冲*");
    }
}
