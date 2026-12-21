using AwesomeAssertions;
using LingFan.Media.Backends.FFmpeg.Interop;

namespace LingFan.Media.Backends.FFmpeg.Tests;

/// <summary>
/// 时间戳到流时间基单位的换算测试：四舍五入而非截断。
/// 解封装器给出的时间戳已按 ticks 取整，1/30 秒或 32/1225 秒这类时间基下
/// 略小于整数的值若截断会退回前一个单位，相邻帧因此拿到相同 PTS。
/// </summary>
public sealed class TimestampConversionTests
{
    /// <summary>ticks 取整略低于整单位时，换算必须回到该单位而不是前一个单位。</summary>
    [Fact]
    public void ToStreamUnits_RoundsInsteadOfTruncating()
    {
        // 1/30 秒 = 333333.33… ticks，取整后的 333333 ticks 应回到第 1 个单位。
        FFmpegTimestamp.ToStreamUnits(TimeSpan.FromTicks(333333), 1.0 / 30.0).Should().Be(1);
        // 32/1225 秒（MP3 帧时长）= 261224.49… ticks，取整后的 261224 ticks 应回到第 1 个单位。
        FFmpegTimestamp.ToStreamUnits(TimeSpan.FromTicks(261224), 32.0 / 1225.0).Should().Be(1);
    }

    /// <summary>整秒与帧边界在 1/30 秒时间基下换算为精确单位。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(10000000, 30)]
    [InlineData(119666667, 359)]
    public void ToStreamUnits_FrameBoundaries_MapToExactUnits(long ticks, long expected)
    {
        FFmpegTimestamp.ToStreamUnits(TimeSpan.FromTicks(ticks), 1.0 / 30.0).Should().Be(expected);
    }

    /// <summary>时间基无效时返回 AV_NOPTS_VALUE（调用方据此写入缺省时间戳）。</summary>
    [Fact]
    public void ToStreamUnits_InvalidTimeBase_ReturnsNoPts()
    {
        FFmpegTimestamp.ToStreamUnits(TimeSpan.FromSeconds(1), 0).Should().Be(FF.AV_NOPTS_VALUE);
    }
}
