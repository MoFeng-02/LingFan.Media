namespace LingFan.Media.Samples.Metrics;

/// <summary>Statistics helpers shared by sample writers.</summary>
public static class MetricsMath
{
    /// <summary>Linear-interpolated percentile over an ascending-sorted list; returns 0 for an empty list.</summary>
    public static double Percentile(IReadOnlyList<double> sortedAscending, double percentile)
    {
        int n = sortedAscending.Count;
        if (n == 0) return 0;
        double p = Math.Clamp(percentile, 0.0, 1.0);
        double pos = (n - 1) * p;
        int lo = (int)Math.Floor(pos);
        int hi = (int)Math.Ceiling(pos);
        if (lo == hi) return sortedAscending[lo];
        double weight = pos - lo;
        return sortedAscending[lo] + (sortedAscending[hi] - sortedAscending[lo]) * weight;
    }

    /// <summary>Builds stage statistics from raw millisecond samples.</summary>
    public static StageStats ToStageStats(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0) return new StageStats();
        var sorted = samples.OrderBy(v => v).ToArray();
        double sum = 0;
        foreach (double v in sorted) sum += v;
        return new StageStats
        {
            Count = sorted.Length,
            Mean = sum / sorted.Length,
            P50 = Percentile(sorted, 0.50),
            P95 = Percentile(sorted, 0.95),
            P99 = Percentile(sorted, 0.99),
            Max = sorted[^1],
        };
    }

    /// <summary>Builds a min/median/max range from run-level samples.</summary>
    public static MetricRange ToRange(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return new MetricRange();
        var sorted = values.OrderBy(v => v).ToArray();
        return new MetricRange
        {
            Min = sorted[0],
            Median = Percentile(sorted, 0.50),
            Max = sorted[^1],
        };
    }

    /// <summary>Builds pooled percentiles from raw millisecond samples.</summary>
    public static AggregateStage ToAggregateStage(IReadOnlyList<double> samples)
    {
        if (samples.Count == 0) return new AggregateStage();
        var sorted = samples.OrderBy(v => v).ToArray();
        return new AggregateStage
        {
            P50 = Percentile(sorted, 0.50),
            P95 = Percentile(sorted, 0.95),
            P99 = Percentile(sorted, 0.99),
        };
    }

    /// <summary>Rounds the median of integer samples to the nearest whole number.</summary>
    public static long MedianRounded(IReadOnlyList<long> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToArray();
        int mid = sorted.Length / 2;
        if (sorted.Length % 2 == 1) return sorted[mid];
        return (long)Math.Round((sorted[mid - 1] + (double)sorted[mid]) / 2.0);
    }
}

/// <summary>Creates run identifiers that sort by UTC start time.</summary>
public static class RunIdGenerator
{
    /// <summary>Creates an id such as "20261222-093000-7f3a2c".</summary>
    public static string Create(DateTimeOffset? utcNow = null)
    {
        var t = (utcNow ?? DateTimeOffset.UtcNow).UtcDateTime;
        string suffix = Guid.NewGuid().ToString("N")[..6];
        return $"{t:yyyyMMdd-HHmmss}-{suffix}";
    }
}
