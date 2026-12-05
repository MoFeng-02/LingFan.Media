using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Video;

namespace LingFan.Media.Video.Tests.Stats;

/// <summary>
/// <see cref="VideoStats"/> 与 <see cref="Audio.AudioStats"/> 结构等价的计数与均值语义。
/// </summary>
/// <remarks>
/// <para>统计类是纯记账：计数用 <c>Interlocked</c>、均值用「总量除次数」、复位全清零。
/// 它不参与画面决策，所以错法都表现为「诊断数字对不上」——排查抖动时看到 0 帧率，
/// 会让人去查解码器，而真正的原因在统计口径。</para>
/// <para>两处容易写错：均值在计数为 0 时必须返回零而不是抛除零；
/// 帧率用「乘 100 存整数」表示，小数位会被截断而非四舍五入。</para>
/// </remarks>
public sealed class VideoStatsTests
{
    /// <summary>新实例的全部计数为零。</summary>
    [Fact]
    public void NewStats_AllCountersAreZero()
    {
        var stats = new VideoStats();

        stats.DecodedFrames.Should().Be(0);
        stats.DroppedFrames.Should().Be(0);
        stats.RenderedFrames.Should().Be(0);
        stats.CurrentFrameRate.Should().Be(0f);
    }

    /// <summary>未记录任何解码时均值返回零而不是抛除零。</summary>
    [Fact]
    public void AverageDecodeTime_BeforeAnyRecord_ReturnsZero()
    {
        var stats = new VideoStats();

        stats.AverageDecodeTime.Should().Be(TimeSpan.Zero);
        stats.AverageRenderTime.Should().Be(TimeSpan.Zero);
    }

    /// <summary>解码计数与耗时累加，均值按次数平均。</summary>
    [Fact]
    public void RecordDecoded_AccumulatesCountAndAverage()
    {
        var stats = new VideoStats();

        stats.RecordDecoded(TimeSpan.FromMilliseconds(10));
        stats.RecordDecoded(TimeSpan.FromMilliseconds(30));

        stats.DecodedFrames.Should().Be(2);
        stats.AverageDecodeTime.Should().Be(TimeSpan.FromMilliseconds(20));
    }

    /// <summary>渲染计数与耗时独立于解码统计。</summary>
    [Fact]
    public void RecordRendered_TracksSeparateFromDecode()
    {
        var stats = new VideoStats();

        stats.RecordDecoded(TimeSpan.FromMilliseconds(8));
        stats.RecordRendered(TimeSpan.FromMilliseconds(4));

        stats.DecodedFrames.Should().Be(1);
        stats.RenderedFrames.Should().Be(1);
        stats.AverageDecodeTime.Should().Be(TimeSpan.FromMilliseconds(8));
        stats.AverageRenderTime.Should().Be(TimeSpan.FromMilliseconds(4));
    }

    /// <summary>丢帧只计数，不参与任何时间均值。</summary>
    [Fact]
    public void RecordDropped_OnlyCounts()
    {
        var stats = new VideoStats();

        stats.RecordDropped();
        stats.RecordDropped();

        stats.DroppedFrames.Should().Be(2);
        stats.AverageDecodeTime.Should().Be(TimeSpan.Zero);
    }

    /// <summary>帧率以两位小数定点的形式存回，读出的值可能被截断。</summary>
    /// <remarks>存的是「乘 100 取整」，29.999 会变成 29.99 而不是 30，这一点必须钉住。</remarks>
    [Theory]
    [InlineData(30f, 30f)]
    [InlineData(29.97f, 29.97f)]
    [InlineData(59.999f, 59.99f)]
    public void UpdateFrameRate_StoresTwoDecimalPlaces(float input, float expected)
    {
        var stats = new VideoStats();

        stats.UpdateFrameRate(input);

        stats.CurrentFrameRate.Should().Be(expected);
    }

    /// <summary>复位把全部六项清零，不残留上一次的均值。</summary>
    [Fact]
    public void Reset_ClearsEveryCounter()
    {
        var stats = new VideoStats();
        stats.RecordDecoded(TimeSpan.FromMilliseconds(10));
        stats.RecordRendered(TimeSpan.FromMilliseconds(5));
        stats.RecordDropped();
        stats.UpdateFrameRate(24f);

        stats.Reset();

        stats.DecodedFrames.Should().Be(0);
        stats.RenderedFrames.Should().Be(0);
        stats.DroppedFrames.Should().Be(0);
        stats.AverageDecodeTime.Should().Be(TimeSpan.Zero);
        stats.AverageRenderTime.Should().Be(TimeSpan.Zero);
        stats.CurrentFrameRate.Should().Be(0f);
    }

    /// <summary>均值按累计总时间除累计次数，不是最近一次的耗时。</summary>
    [Fact]
    public void AverageDecodeTime_IsCumulativeNotLatest()
    {
        var stats = new VideoStats();
        stats.RecordDecoded(TimeSpan.FromMilliseconds(2));
        stats.RecordDecoded(TimeSpan.FromMilliseconds(2));
        stats.RecordDecoded(TimeSpan.FromMilliseconds(26));

        stats.AverageDecodeTime.Should().Be(TimeSpan.FromMilliseconds(10));
    }
}
