using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Audio.Tests.Stats;

/// <summary>
/// <see cref="AudioStats"/> 的计数、平均值与复位。
/// </summary>
/// <remarks>
/// <para>统计对象是诊断面：数值错了不会让声音变差，但会让排查方向整个跑偏
/// （比如把解码慢误判成上屏慢）。用例因此对每个计数与平均值的语义都单独钉一条。</para>
/// <para>平均值在零样本时必须是零而不是除零异常或 NaN——管线刚启动时就会出现这种查询。</para>
/// </remarks>
public sealed class AudioStatsTests
{
    /// <summary>新统计对象各项计数为零，平均时间为零。</summary>
    [Fact]
    public void NewStats_AreZeroed()
    {
        var stats = new AudioStats();

        stats.DecodedFrames.Should().Be(0);
        stats.SubmittedFrames.Should().Be(0);
        stats.DroppedFrames.Should().Be(0);
        stats.BufferUnderrunCount.Should().Be(0);
        stats.AverageDecodeTime.Should().Be(TimeSpan.Zero);
        stats.OutputLatency.Should().Be(TimeSpan.Zero);
    }

    /// <summary>解码计数按调用次数累加，同时累计耗时。</summary>
    [Fact]
    public void RecordDecoded_AccumulatesCountAndTime()
    {
        var stats = new AudioStats();

        stats.RecordDecoded(TimeSpan.FromMilliseconds(4));
        stats.RecordDecoded(TimeSpan.FromMilliseconds(6));

        stats.DecodedFrames.Should().Be(2);
        stats.AverageDecodeTime.Should().Be(TimeSpan.FromMilliseconds(5));
    }

    /// <summary>平均解码时间按总耗时除以帧数，而不是取最近一次。</summary>
    [Fact]
    public void AverageDecodeTime_IsMeanNotLast()
    {
        var stats = new AudioStats();
        stats.RecordDecoded(TimeSpan.FromMilliseconds(1));
        stats.RecordDecoded(TimeSpan.FromMilliseconds(9));

        stats.AverageDecodeTime.Should().Be(TimeSpan.FromMilliseconds(5));
    }

    /// <summary>提交与丢弃各自独立计数。</summary>
    [Fact]
    public void RecordSubmittedAndDropped_CountIndependently()
    {
        var stats = new AudioStats();

        stats.RecordSubmitted();
        stats.RecordSubmitted();
        stats.RecordDropped();

        stats.SubmittedFrames.Should().Be(2);
        stats.DroppedFrames.Should().Be(1);
    }

    /// <summary>欠载计数按次累加。</summary>
    [Fact]
    public void RecordBufferUnderrun_Counts()
    {
        var stats = new AudioStats();

        stats.RecordBufferUnderrun();
        stats.RecordBufferUnderrun();
        stats.RecordBufferUnderrun();

        stats.BufferUnderrunCount.Should().Be(3);
    }

    /// <summary>输出延迟保存最近一次的值，不做累加。</summary>
    [Fact]
    public void UpdateOutputLatency_ReplacesValue()
    {
        var stats = new AudioStats();

        stats.UpdateOutputLatency(TimeSpan.FromMilliseconds(20));
        stats.UpdateOutputLatency(TimeSpan.FromMilliseconds(35));

        stats.OutputLatency.Should().Be(TimeSpan.FromMilliseconds(35));
    }

    /// <summary>复位把全部计数与耗时清零，包括平均值。</summary>
    [Fact]
    public void Reset_ClearsEverything()
    {
        var stats = new AudioStats();
        stats.RecordDecoded(TimeSpan.FromMilliseconds(3));
        stats.RecordSubmitted();
        stats.RecordDropped();
        stats.RecordBufferUnderrun();
        stats.UpdateOutputLatency(TimeSpan.FromMilliseconds(12));

        stats.Reset();

        stats.DecodedFrames.Should().Be(0);
        stats.SubmittedFrames.Should().Be(0);
        stats.DroppedFrames.Should().Be(0);
        stats.BufferUnderrunCount.Should().Be(0);
        stats.AverageDecodeTime.Should().Be(TimeSpan.Zero);
        stats.OutputLatency.Should().Be(TimeSpan.Zero);
    }

    /// <summary>复位后可以继续计数，不复位不残留旧值到新平均值里。</summary>
    [Fact]
    public void AfterReset_AverageRestarts()
    {
        var stats = new AudioStats();
        stats.RecordDecoded(TimeSpan.FromMilliseconds(100));
        stats.Reset();

        stats.RecordDecoded(TimeSpan.FromMilliseconds(2));

        stats.AverageDecodeTime.Should().Be(TimeSpan.FromMilliseconds(2));
    }
}
