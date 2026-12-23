using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Harness;

/// <summary>Builds per-run metrics, aggregates and code-evaluated checks for the harness.</summary>
internal static class HarnessMetrics
{
    /// <summary>Converts one measured run into its metrics record.</summary>
    public static RunMetrics ToRunMetrics(int index, RunResult result)
    {
        return new RunMetrics
        {
            Index = index,
            WallMs = result.WallMs,
            ThroughputFps = result.ThroughputFps,
            FramesDecoded = null,
            FramesDelivered = result.FramesDelivered,
            FramesDropped = result.FramesDropped,
            FramesOutput = result.FramesOutput,
            PeakWorkingSetBytes = result.PeakWorkingSetBytes,
            PeakManagedHeapBytes = result.PeakManagedHeapBytes,
            StagesMs = new Dictionary<string, StageStats>
            {
                ["frameArrival"] = MetricsMath.ToStageStats(result.FrameArrivalMs),
            },
        };
    }

    /// <summary>Aggregates measured runs and pooled frame-arrival samples.</summary>
    public static AggregateInfo Aggregate(List<RunMetrics> runs, List<double> arrivalSamples)
    {
        if (runs.Count == 0) return new AggregateInfo();
        return new AggregateInfo
        {
            WallMs = MetricsMath.ToRange(runs.Select(run => run.WallMs).ToList()),
            ThroughputFps = MetricsMath.ToRange(runs.Select(run => run.ThroughputFps).ToList()),
            FramesDecoded = null,
            FramesDelivered = MetricsMath.MedianRounded(runs.Select(run => run.FramesDelivered).ToList()),
            FramesDropped = MetricsMath.MedianRounded(runs.Select(run => run.FramesDropped).ToList()),
            FramesOutput = MetricsMath.MedianRounded(runs.Select(run => run.FramesOutput).ToList()),
            PeakWorkingSetBytes = runs.Max(run => run.PeakWorkingSetBytes),
            PeakManagedHeapBytes = runs.Max(run => run.PeakManagedHeapBytes),
            StagesMs = new Dictionary<string, AggregateStage>
            {
                ["frameArrival"] = MetricsMath.ToAggregateStage(arrivalSamples),
            },
        };
    }

    /// <summary>Evaluates the harness assertions over the measured runs and optional capture run.</summary>
    public static List<CheckResult> EvaluateChecks(List<RunMetrics> runs, RunResult? captureResult, int expectedRuns)
    {
        var checks = new List<CheckResult>
        {
            new()
            {
                Id = "runs-completed",
                Passed = runs.Count == expectedRuns,
                Detail = $"measured={runs.Count}/{expectedRuns}",
            },
        };
        if (runs.Count == 0) return checks;

        string delivered = string.Join(",", runs.Select(run => run.FramesDelivered));
        string output = string.Join(",", runs.Select(run => run.FramesOutput));
        string dropped = string.Join(",", runs.Select(run => run.FramesDropped));
        checks.Add(new CheckResult
        {
            Id = "frames-delivered",
            Passed = runs.All(run => run.FramesDelivered > 0 && run.FramesOutput == run.FramesDelivered),
            Detail = $"delivered=[{delivered}] output=[{output}]",
        });
        checks.Add(new CheckResult
        {
            Id = "no-drops",
            Passed = runs.All(run => run.FramesDropped == 0),
            Detail = $"dropped=[{dropped}]",
        });
        checks.Add(new CheckResult
        {
            Id = "frames-consistent",
            Passed = runs.Select(run => run.FramesDelivered).Distinct().Count() == 1,
            Detail = $"delivered=[{delivered}]",
        });
        if (captureResult is not null)
        {
            checks.Add(new CheckResult
            {
                Id = "capture-frames-match",
                Passed = captureResult.FramesDelivered == runs[0].FramesDelivered,
                Detail = $"capture={captureResult.FramesDelivered} measured=[{delivered}]",
            });
        }
        return checks;
    }
}
