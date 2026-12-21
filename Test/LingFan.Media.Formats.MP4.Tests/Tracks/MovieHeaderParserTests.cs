using AwesomeAssertions;
using LingFan.Media.Formats.MP4.Tracks;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="MovieHeaderParser"/> 对 mvhd 的解析：version 决定位宽、timescale 为零即拒、
/// 不确定时长原样保留。
/// </summary>
/// <remarks>
/// 影片 timescale 是 elst 段时长与整体呈现时间的单位，读错会让整个文件的时长与定位点等比偏移。
/// 用例直接以手算字节为输入，期望值来自 ISO/IEC 14496-12 第 8.2.2 节。
/// </remarks>
public sealed class MovieHeaderParserTests
{
    [Fact]
    public void Parse_Version0_ReadsThirtyTwoBitFields()
    {
        byte[] payload = new FullBoxPayload(0)
            .U32(0)          // creation_time
            .U32(0)          // modification_time
            .U32(1000)       // timescale
            .U32(30000)      // duration = 30 秒
            .ToArray();

        MovieHeader header = MovieHeaderParser.Parse(payload);

        header.Timescale.Should().Be(1000u);
        header.Duration.Should().Be(30000ul);
    }

    [Fact]
    public void Parse_Version1_ReadsSixtyFourBitDuration()
    {
        byte[] payload = new FullBoxPayload(1)
            .U64(0)
            .U64(0)
            .U32(1000)
            .U64(0x2_0000_0000)
            .ToArray();

        MovieHeader header = MovieHeaderParser.Parse(payload);

        header.Timescale.Should().Be(1000u);
        header.Duration.Should().Be(0x2_0000_0000ul);
    }

    /// <summary>全 1 时长表示「不确定」，按原值保留而不是折算成某个哨兵。</summary>
    [Fact]
    public void Parse_IndeterminateDuration_IsPreserved()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).U32(1000).U32(uint.MaxValue).ToArray();

        MovieHeaderParser.Parse(payload).Duration.Should().Be(uint.MaxValue);
    }

    [Fact]
    public void Parse_ZeroTimescale_Throws()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).U32(0).U32(0).U32(1000).ToArray();

        var act = () => MovieHeaderParser.Parse(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*timescale*");
    }

    [Fact]
    public void Parse_TruncatedPayload_Throws()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).ToArray();

        var act = () => MovieHeaderParser.Parse(payload);

        act.Should().Throw<NotSupportedException>();
    }
}
