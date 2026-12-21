using System.Runtime.InteropServices;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Outputs.Shared.Pcm;

namespace LingFan.Media.Outputs.Shared.Tests;

/// <summary>
/// <see cref="PcmS16"/> 的归一转换契约：S16/S32/F32 到交错 S16 的取位与饱和口径、
/// 源数据不足时拒绝而不是越界读取、未知格式 fail-closed。
/// </summary>
public sealed class PcmS16Tests
{
    [Fact]
    public void BytesPerSample_KnownFormats_MatchesSampleWidth()
    {
        PcmS16.BytesPerSample(SampleFormat.S16).Should().Be(2);
        PcmS16.BytesPerSample(SampleFormat.S32).Should().Be(4);
        PcmS16.BytesPerSample(SampleFormat.F32).Should().Be(4);
    }

    [Fact]
    public void BytesPerSample_UnknownFormat_Throws()
    {
        var act = () => PcmS16.BytesPerSample((SampleFormat)99);

        act.Should().Throw<NotSupportedException>();
    }

    /// <summary>S16 直传：源数据比目标采样数更长（含填充）时只取目标长度，不得因源更长而抛错。</summary>
    [Fact]
    public void ConvertTo_S16WithOversizedSource_CopiesOnlyDestinationSamples()
    {
        short[] source = [1, -2, 3, 4, 5, 6];
        var src = new byte[source.Length * 2];
        MemoryMarshal.Cast<short, byte>(source).CopyTo(src);
        var dst = new short[3];

        PcmS16.ConvertTo(src, dst, SampleFormat.S16);

        dst.Should().Equal(1, -2, 3);
    }

    [Fact]
    public void ConvertTo_S32_TakesHighSixteenBits()
    {
        int[] source = [unchecked((int)0x1234_5678), unchecked((int)0xFFFF_8000)];
        var src = new byte[source.Length * 4];
        MemoryMarshal.Cast<int, byte>(source).CopyTo(src);
        var dst = new short[2];

        PcmS16.ConvertTo(src, dst, SampleFormat.S32);

        dst.Should().Equal(0x1234, (short)-1);
    }

    [Fact]
    public void ConvertTo_F32_ScalesAndSaturates()
    {
        float[] source = [0.5f, -0.5f, 2.0f, -2.0f];
        var src = new byte[source.Length * 4];
        MemoryMarshal.Cast<float, byte>(source).CopyTo(src);
        var dst = new short[4];

        PcmS16.ConvertTo(src, dst, SampleFormat.F32);

        dst.Should().Equal((short)16384, (short)-16384, (short)32767, (short)-32768);
    }

    /// <summary>源字节不足以覆盖目标采样数时必须拒绝，不得越界读取帧尾之外的内存。</summary>
    [Theory]
    [InlineData(SampleFormat.S16, 2)]
    [InlineData(SampleFormat.S32, 4)]
    [InlineData(SampleFormat.F32, 4)]
    public void ConvertTo_InsufficientSourceBytes_ThrowsArgumentException(SampleFormat format, int bytesPerSample)
    {
        var src = new byte[3 * bytesPerSample - 1];
        var dst = new short[3];

        var act = () => PcmS16.ConvertTo(src, dst, format);

        act.Should().ThrowExactly<ArgumentException>();
    }

    [Fact]
    public void ConvertTo_UnknownFormat_ThrowsNotSupported()
    {
        var src = new byte[16];
        var dst = new short[4];

        var act = () => PcmS16.ConvertTo(src, dst, (SampleFormat)99);

        act.Should().Throw<NotSupportedException>();
    }
}
