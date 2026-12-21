using AwesomeAssertions;
using LingFan.Media.Formats.MP4.Tracks;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="MediaHeaderParser"/> 对 mdhd 的解析：version 决定时间字段位宽、timescale 为零即拒、
/// 5bit×3 打包语言码解包。
/// </summary>
/// <remarks>
/// timescale 是 stts/ctts/elst 的统一时间单位，读错会让整条轨道的时间轴等比偏移且不报错。
/// 用例以手算字节为输入，期望值来自 ISO/IEC 14496-12 第 8.8 节的字段序而非实现。
/// </remarks>
public sealed class MediaHeaderParserTests
{
    [Fact]
    public void Parse_Version0_ReadsThirtyTwoBitTimes()
    {
        byte[] payload = new FullBoxPayload(0)
            .U32(0)          // creation_time
            .U32(0)          // modification_time
            .U32(90000)      // timescale
            .U32(180000)     // duration
            .U16(0)          // language（未声明）
            .ToArray();

        MediaHeader header = MediaHeaderParser.Parse(payload);

        header.Timescale.Should().Be(90000u);
        header.Duration.Should().Be(180000ul);
        header.Language.Should().BeNull();
    }

    [Fact]
    public void Parse_Version1_ReadsSixtyFourBitTimes()
    {
        byte[] payload = new FullBoxPayload(1)
            .U64(0)                 // creation_time
            .U64(0)                 // modification_time
            .U32(48000)             // timescale
            .U64(0x1_0000_0000)     // duration（超出 32 位）
            .U16(0)
            .ToArray();

        MediaHeader header = MediaHeaderParser.Parse(payload);

        header.Timescale.Should().Be(48000u);
        header.Duration.Should().Be(0x1_0000_0000ul);
    }

    [Fact]
    public void Parse_ZeroTimescale_Throws()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).U32(0).U32(0).U16(0).ToArray();

        var act = () => MediaHeaderParser.Parse(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*timescale*");
    }

    [Fact]
    public void Parse_TruncatedPayload_Throws()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).ToArray();

        var act = () => MediaHeaderParser.Parse(payload);

        act.Should().Throw<NotSupportedException>();
    }

    /// <summary>打包语言码 'und'（u=0x15, n=0x0E, d=0x04）解包为三字母码。</summary>
    [Fact]
    public void Parse_PackedLanguage_DecodesThreeLetters()
    {
        ushort packed = (0x15 << 10) | (0x0E << 5) | 0x04;
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).U32(1000).U32(1000).U16(packed).ToArray();

        MediaHeaderParser.Parse(payload).Language.Should().Be("und");
    }

    /// <summary>打包语言码 'eng' 同样解包（e=5, n=14, g=7）。</summary>
    [Fact]
    public void Parse_EnglishLanguage_DecodesEng()
    {
        ushort packed = (5 << 10) | (14 << 5) | 7;
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).U32(1000).U32(1000).U16(packed).ToArray();

        MediaHeaderParser.Parse(payload).Language.Should().Be("eng");
    }

    /// <summary>语言字段为 0 表示未声明，返回 null 而不是三个反引号字符。</summary>
    [Fact]
    public void Parse_ZeroLanguage_ReturnsNull()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).U32(1000).U32(1000).U16(0).ToArray();

        MediaHeaderParser.Parse(payload).Language.Should().BeNull();
    }
}
