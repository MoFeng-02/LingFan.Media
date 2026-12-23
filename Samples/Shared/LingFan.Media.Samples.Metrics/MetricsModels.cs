using System.Text.Json.Nodes;

namespace LingFan.Media.Samples.Metrics;

/// <summary>metrics.json: quantitative measurements of one sample invocation.</summary>
public sealed class MetricsDocument
{
    /// <summary>Schema version.</summary>
    public string SchemaVersion { get; set; } = MetricsSchema.Version;

    /// <summary>Document kind ("metrics").</summary>
    public string Kind { get; set; } = MetricsSchema.MetricsKind;

    /// <summary>Run identifier shared by all documents in the bundle.</summary>
    public string RunId { get; set; } = "";

    /// <summary>Stable sample id.</summary>
    public string SampleId { get; set; } = "";

    /// <summary>"Debug" or "Release".</summary>
    public string Configuration { get; set; } = "";

    /// <summary>"passed", "failed" or "error".</summary>
    public string Status { get; set; } = MetricsSchema.StatusPassed;

    /// <summary>Process exit code: 0 passed, 1 check failed, 2 error.</summary>
    public int ExitCode { get; set; }

    /// <summary>Error summary when the run aborted; otherwise null.</summary>
    public string? Error { get; set; }

    /// <summary>Number of warmup and measured runs.</summary>
    public MeasurementInfo Measurement { get; set; } = new();

    /// <summary>Per-run measurements.</summary>
    public List<RunMetrics> Runs { get; set; } = new();

    /// <summary>Aggregated measurements across measured runs.</summary>
    public AggregateInfo Aggregate { get; set; } = new();

    /// <summary>Assertions evaluated by code; AI analysis does not replace them.</summary>
    public List<CheckResult> Checks { get; set; } = new();

    /// <summary>Sample-specific structured data.</summary>
    public JsonObject Custom { get; set; } = new();
}

/// <summary>Warmup and measured run counts.</summary>
public sealed class MeasurementInfo
{
    /// <summary>Warmup runs excluded from aggregation.</summary>
    public int WarmupRuns { get; set; }

    /// <summary>Measured runs included in aggregation.</summary>
    public int MeasuredRuns { get; set; }
}

/// <summary>Measurements of a single measured run.</summary>
public sealed class RunMetrics
{
    /// <summary>Zero-based index among measured runs.</summary>
    public int Index { get; set; }

    /// <summary>Wall time from opening the source to playback end, in milliseconds.</summary>
    public double WallMs { get; set; }

    /// <summary>Frames delivered per wall-clock second.</summary>
    public double ThroughputFps { get; set; }

    /// <summary>Decoded frames when the backend exposes a count; null otherwise.</summary>
    public long? FramesDecoded { get; set; }

    /// <summary>Frames delivered to the consumer callback.</summary>
    public long FramesDelivered { get; set; }

    /// <summary>Frames reported dropped by the player.</summary>
    public long FramesDropped { get; set; }

    /// <summary>Frames produced by the sample after processing.</summary>
    public long FramesOutput { get; set; }

    /// <summary>Peak working set of the process in bytes.</summary>
    public long PeakWorkingSetBytes { get; set; }

    /// <summary>Peak managed heap in bytes.</summary>
    public long PeakManagedHeapBytes { get; set; }

    /// <summary>Stage name to statistics, all values in milliseconds.</summary>
    public Dictionary<string, StageStats> StagesMs { get; set; } = new();
}

/// <summary>Distribution statistics of a stage in milliseconds.</summary>
public sealed class StageStats
{
    /// <summary>Sample count.</summary>
    public int Count { get; set; }

    /// <summary>Arithmetic mean.</summary>
    public double Mean { get; set; }

    /// <summary>Median.</summary>
    public double P50 { get; set; }

    /// <summary>95th percentile.</summary>
    public double P95 { get; set; }

    /// <summary>99th percentile.</summary>
    public double P99 { get; set; }

    /// <summary>Maximum sample.</summary>
    public double Max { get; set; }
}

/// <summary>Aggregated percentiles of a stage across measured runs.</summary>
public sealed class AggregateStage
{
    /// <summary>Median of the pooled samples.</summary>
    public double P50 { get; set; }

    /// <summary>95th percentile of the pooled samples.</summary>
    public double P95 { get; set; }

    /// <summary>99th percentile of the pooled samples.</summary>
    public double P99 { get; set; }
}

/// <summary>Aggregated measurements across measured runs.</summary>
public sealed class AggregateInfo
{
    /// <summary>Distribution of per-run wall time in milliseconds.</summary>
    public MetricRange WallMs { get; set; } = new();

    /// <summary>Distribution of per-run throughput in frames per second.</summary>
    public MetricRange ThroughputFps { get; set; } = new();

    /// <summary>Decoded frames when every run reported the same value; otherwise null.</summary>
    public long? FramesDecoded { get; set; }

    /// <summary>Median delivered frame count across measured runs.</summary>
    public long FramesDelivered { get; set; }

    /// <summary>Median dropped frame count across measured runs.</summary>
    public long FramesDropped { get; set; }

    /// <summary>Median output frame count across measured runs.</summary>
    public long FramesOutput { get; set; }

    /// <summary>Maximum peak working set across measured runs in bytes.</summary>
    public long PeakWorkingSetBytes { get; set; }

    /// <summary>Maximum peak managed heap across measured runs in bytes.</summary>
    public long PeakManagedHeapBytes { get; set; }

    /// <summary>Stage name to pooled percentiles, all values in milliseconds.</summary>
    public Dictionary<string, AggregateStage> StagesMs { get; set; } = new();
}

/// <summary>Minimum, median and maximum of run-level samples.</summary>
public sealed class MetricRange
{
    /// <summary>Minimum value.</summary>
    public double Min { get; set; }

    /// <summary>Median value.</summary>
    public double Median { get; set; }

    /// <summary>Maximum value.</summary>
    public double Max { get; set; }
}

/// <summary>Result of one code-evaluated assertion.</summary>
public sealed class CheckResult
{
    /// <summary>Stable check id.</summary>
    public string Id { get; set; } = "";

    /// <summary>Whether the assertion passed.</summary>
    public bool Passed { get; set; }

    /// <summary>Human-readable evidence.</summary>
    public string Detail { get; set; } = "";
}
