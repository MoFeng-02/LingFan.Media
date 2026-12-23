using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Builds per-run metrics, aggregates and code-evaluated checks for the composite effect sample.</summary>
internal static class CompositeMetrics
{
    public static RunMetrics ToRunMetrics(int index, CompositeRunResult result)
    {
        var effect = new List<double>(result.GradeMs.Count);
        for (int i = 0; i < result.GradeMs.Count; i++)
            effect.Add(result.GradeMs[i] + result.BlurMs[i] + result.VignetteMs[i] + result.OverlayMs[i]);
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
                ["convert"] = MetricsMath.ToStageStats(result.ConvertMs),
                ["grade"] = MetricsMath.ToStageStats(result.GradeMs),
                ["blur"] = MetricsMath.ToStageStats(result.BlurMs),
                ["vignette"] = MetricsMath.ToStageStats(result.VignetteMs),
                ["overlay"] = MetricsMath.ToStageStats(result.OverlayMs),
                ["effect"] = MetricsMath.ToStageStats(effect),
                ["encodeWrite"] = MetricsMath.ToStageStats(result.EncodeWriteMs),
                ["encode"] = MetricsMath.ToStageStats(new List<double> { result.EncodeFinalizeMs }),
                ["foregroundDecode"] = MetricsMath.ToStageStats(new List<double> { result.ForegroundDecodeMs }),
            },
        };
    }

    public static AggregateInfo Aggregate(List<RunMetrics> runs, Dictionary<string, List<double>> pooled)
    {
        if (runs.Count == 0) return new AggregateInfo();
        var stages = new Dictionary<string, AggregateStage>();
        foreach ((string name, List<double> samples) in pooled)
            stages[name] = MetricsMath.ToAggregateStage(samples);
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
            StagesMs = stages,
        };
    }

    public static List<CheckResult> EvaluateChecks(
        List<RunMetrics> runs,
        List<CompositeRunResult> results,
        int expectedRuns,
        long? captureFrames,
        string? captureDigest,
        List<string> measuredDigests,
        List<string> outputs,
        string runDirectory,
        long decodedFrames)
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
        if (runs.Count == 0 || results.Count == 0) return checks;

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
        if (captureFrames.HasValue)
        {
            checks.Add(new CheckResult
            {
                Id = "capture-frames-match",
                Passed = captureFrames.Value == runs[0].FramesDelivered,
                Detail = $"capture={captureFrames.Value} measured=[{delivered}]",
            });
        }

        var digests = new List<string>(measuredDigests);
        if (captureDigest is not null) digests.Add(captureDigest);
        checks.Add(new CheckResult
        {
            Id = "effect-deterministic",
            Passed = digests.Count >= 2 && digests.Distinct().Count() == 1,
            Detail = $"distinct output digests={digests.Distinct().Count()} across {digests.Count} runs",
        });

        int existing = outputs.Count(path => File.Exists(Path.Combine(runDirectory, path)) && new FileInfo(Path.Combine(runDirectory, path)).Length > 0);
        checks.Add(new CheckResult
        {
            Id = "output-files-exist",
            Passed = outputs.Count > 0 && existing == outputs.Count,
            Detail = $"non-empty outputs={existing}/{outputs.Count}",
        });
        checks.Add(new CheckResult
        {
            Id = "output-decodable",
            Passed = decodedFrames == runs[0].FramesOutput && decodedFrames > 0,
            Detail = $"decoded output frames={decodedFrames} expected={runs[0].FramesOutput}",
        });

        bool synced = results.All(result =>
            result.ForegroundFrames > 0
            && result.ForegroundMatchedFrames == result.FramesDelivered
            && result.MaxForegroundPtsDistanceMs <= 100.0);
        checks.Add(new CheckResult
        {
            Id = "foreground-sync",
            Passed = synced,
            Detail = string.Join("; ", results.Select(result =>
                $"matched={result.ForegroundMatchedFrames}/{result.FramesDelivered} fgFrames={result.ForegroundFrames} maxPtsDistanceMs={result.MaxForegroundPtsDistanceMs:0.##}")),
        });

        bool clonesClosed = results.All(IsCloneLedgerClosed);
        checks.Add(new CheckResult
        {
            Id = "refcount-closed",
            Passed = clonesClosed,
            Detail = string.Join("; ", results.Select(result =>
                $"main={result.MainCloneLedger.Count}/{result.FramesDelivered} failures={result.MainCloneFailures} fg={result.ForegroundCloneLedger.Count}/{result.ForegroundFrames} fgFailures={result.ForegroundCloneFailures}")),
        });
        return checks;
    }

    private static bool IsCloneLedgerClosed(CompositeRunResult result)
    {
        if (result.MainCloneFailures > 0 || result.ForegroundCloneFailures > 0) return false;
        if (result.MainCloneLedger.Count != result.FramesDelivered) return false;
        if (result.ForegroundCloneLedger.Count != result.ForegroundFrames) return false;
        return AllClosed(result.MainCloneLedger) && AllClosed(result.ForegroundCloneLedger);
    }

    private static bool AllClosed(List<CloneLedgerEntry> ledger)
    {
        foreach (CloneLedgerEntry entry in ledger)
        {
            if (entry.RefAfterClone != 2 || entry.RefAfterRelease != 1 || entry.RefAfterPlayerDispose != 0) return false;
        }
        return ledger.Count > 0;
    }
}
