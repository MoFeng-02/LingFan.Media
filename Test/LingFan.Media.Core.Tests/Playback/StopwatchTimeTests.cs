using AwesomeAssertions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>平台单调时钟换算的跨频率契约测试。</summary>
public sealed class StopwatchTimeTests
{
    [Theory]
    [InlineData(10_000_000L, 1_000_000L)]
    [InlineData(1_000_000_000L, 100_000_000L)]
    [InlineData(3_000_000L, 300_000L)]
    public void FromMilliseconds_UsesSuppliedFrequency(long frequency, long expected)
    {
        StopwatchTime.FromMilliseconds(100.0, frequency).Should().Be(expected);
    }

    [Fact]
    public void ToMilliseconds_OneGigahertz_DoesNotAssumeTenMegahertz()
    {
        StopwatchTime.ToMilliseconds(100_000_000L, 1_000_000_000L).Should().Be(100.0);
    }

    [Fact]
    public void Conversion_PreservesZeroAndSubMillisecondPrecision()
    {
        StopwatchTime.FromMilliseconds(0.0, 1_000_000_000L).Should().Be(0L);
        StopwatchTime.ToMilliseconds(500_000L, 1_000_000_000L).Should().Be(0.5);
    }
}
