using AwesomeAssertions;
using LingFan.Media.Formats.MP4.Tracks;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="EditListParser"/> 的首期范围约束：只接受单 entry 且 media_rate=1.0 的形态，
/// 多 entry / 变速 / 空表一律显式拒绝。
/// </summary>
/// <remarks>
/// 编辑列表错译会让整体音画偏移且播放器不会报错，因此「宁拒不错」是本解析器的契约：
/// 超出范围的输入必须抛 <see cref="NotSupportedException"/> 交给回退，不得猜测。
/// 用例把拒绝路径当作主要目标，正常路径只覆盖两种首期支持的形态。
/// </remarks>
public sealed class EditListParserTests
{
    private const int NormalRate = 0x00010000;

    [Fact]
    public void ParseSingleEntry_Version0_ReadsThirtyTwoBitMediaTime()
    {
        byte[] payload = new FullBoxPayload(0)
            .U32(1)          // entry_count
            .U32(5000)       // segment_duration
            .I32(1024)       // media_time
            .I32(NormalRate)
            .ToArray();

        EditListEntry entry = EditListParser.ParseSingleEntry(payload);

        entry.SegmentDuration.Should().Be(5000ul);
        entry.MediaTime.Should().Be(1024);
        entry.MediaRate.Should().Be(NormalRate);
    }

    [Fact]
    public void ParseSingleEntry_Version1_ReadsSixtyFourBitMediaTime()
    {
        byte[] payload = new FullBoxPayload(1)
            .U32(1)
            .U64(0x1_0000_0000)
            .I64(0x2_0000_0000)
            .I32(NormalRate)
            .ToArray();

        EditListEntry entry = EditListParser.ParseSingleEntry(payload);

        entry.SegmentDuration.Should().Be(0x1_0000_0000ul);
        entry.MediaTime.Should().Be(0x2_0000_0000);
    }

    /// <summary>media_time=-1 表示前置空编辑，是首期支持的形态。</summary>
    [Fact]
    public void ParseSingleEntry_NegativeOneMediaTime_IsAccepted()
    {
        byte[] payload = new FullBoxPayload(0).U32(1).U32(2000).I32(-1).I32(NormalRate).ToArray();

        EditListParser.ParseSingleEntry(payload).MediaTime.Should().Be(-1);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(2u)]
    [InlineData(10u)]
    public void ParseSingleEntry_MultipleOrEmptyEntries_Throws(uint count)
    {
        byte[] payload = new FullBoxPayload(0).U32(count).U32(5000).I32(0).I32(NormalRate).ToArray();

        var act = () => EditListParser.ParseSingleEntry(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*单 entry*");
    }

    [Theory]
    [InlineData(0x00008000)]   // 0.5x
    [InlineData(0x00020000)]   // 2.0x
    [InlineData(0)]
    [InlineData(-0x00010000)]
    public void ParseSingleEntry_NonUnitMediaRate_Throws(int rate)
    {
        byte[] payload = new FullBoxPayload(0).U32(1).U32(5000).I32(0).I32(rate).ToArray();

        var act = () => EditListParser.ParseSingleEntry(payload);

        act.Should().Throw<NotSupportedException>().WithMessage("*media_rate*");
    }

    [Fact]
    public void ParseSingleEntry_TruncatedPayload_Throws()
    {
        byte[] payload = new FullBoxPayload(0).U32(1).U32(5000).ToArray();

        var act = () => EditListParser.ParseSingleEntry(payload);

        act.Should().Throw<NotSupportedException>();
    }
}
