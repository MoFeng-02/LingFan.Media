using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.DeterministicFrames;

/// <summary>Builds metrics, checks and deterministic evidence files for the deterministic frames sample.</summary>
internal static class DeterministicReport
{
    public static RunMetrics ToRunMetrics(int index, PassResult result)
    {
        return new RunMetrics
        {
            Index = index,
            WallMs = result.WallMs,
            ThroughputFps = result.ThroughputFps,
            FramesDecoded = null,
            FramesDelivered = result.FramesDelivered,
            FramesDropped = result.FramesDropped,
            FramesOutput = result.Frames.Count,
            PeakWorkingSetBytes = result.PeakWorkingSetBytes,
            PeakManagedHeapBytes = result.PeakManagedHeapBytes,
            StagesMs = new Dictionary<string, StageStats>
            {
                ["frameArrival"] = MetricsMath.ToStageStats(result.FrameArrivalMs),
                ["hash"] = MetricsMath.ToStageStats(result.HashMs),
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

    public static List<string> WriteOutputs(RunBundle bundle, List<PassResult> passes, List<SeekCheck> seekChecks, FrameTimeline timeline, double durationMs)
    {
        string outputDir = bundle.OutputDirectory;
        Directory.CreateDirectory(outputDir);
        List<FrameMetadata> frames = passes[0].Frames;

        var metadata = new StringBuilder();
        metadata.Append("index,pts_ms,duration_ms,effective_duration_ms,keyframe,width,height,format,rotation,hash\n");
        foreach (FrameMetadata frame in frames)
        {
            metadata.Append(frame.Index.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Fmt(frame.PtsMs)).Append(',')
                .Append(Fmt(frame.DurationMs)).Append(',')
                .Append(Fmt(timeline.EndMs(frame.Index) - frame.PtsMs)).Append(',')
                .Append(frame.KeyFrame ? "true" : "false").Append(',')
                .Append(frame.Width.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(frame.Height.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(frame.Format).Append(',')
                .Append(frame.RotationDegrees.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(frame.Hash).Append('\n');
        }
        File.WriteAllText(Path.Combine(outputDir, "frame-metadata.csv"), metadata.ToString());

        var mapping = new StringBuilder();
        mapping.Append("time_ms,frame_index,frame_pts_ms,frame_hash\n");
        int timelineSamples = 0;
        if (durationMs > 0 && frames.Count > 0)
        {
            for (double t = 0; t <= durationMs + 0.001; t += 500.0)
            {
                double time = Math.Min(t, durationMs);
                int index = timeline.MapTime(time);
                if (index < 0 || index >= frames.Count) continue;
                FrameMetadata frame = frames[index];
                mapping.Append(Fmt(time)).Append(',').Append(index.ToString(CultureInfo.InvariantCulture)).Append(',').Append(Fmt(frame.PtsMs)).Append(',').Append(frame.Hash).Append('\n');
                timelineSamples++;
            }
        }
        File.WriteAllText(Path.Combine(outputDir, "timeline-map.csv"), mapping.ToString());

        var report = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["sampleId"] = DeterministicConstants.SampleId,
            ["runId"] = bundle.RunId,
            ["frameCount"] = frames.Count,
            ["repeatHashesIdentical"] = passes.Count >= 2 && frames.Select(f => f.Hash).SequenceEqual(passes[1].Frames.Select(f => f.Hash)),
            ["repeatPtsIdentical"] = passes.Count >= 2 && frames.Select(f => f.PtsMs).SequenceEqual(passes[1].Frames.Select(f => f.PtsMs)),
            ["passes"] = new JsonArray(passes.Select((pass, i) => (JsonNode?)new JsonObject
            {
                ["pass"] = i,
                ["frameCount"] = pass.Frames.Count,
                ["hashes"] = ToJsonArray(pass.Frames.Select(frame => frame.Hash)),
                ["ptsMs"] = new JsonArray(pass.Frames.Select(frame => (JsonNode?)JsonValue.Create(frame.PtsMs)).ToArray()),
            }).ToArray()),
            ["seekChecks"] = new JsonArray(seekChecks.Select(check => (JsonNode?)new JsonObject
            {
                ["targetMs"] = check.TargetMs,
                ["foundPtsMs"] = double.IsNaN(check.FoundPtsMs) ? null : check.FoundPtsMs,
                ["sequentialIndex"] = check.SequentialIndex,
                ["hashMatch"] = check.HashMatch,
                ["foundHash"] = check.FoundHash,
                ["expectedHash"] = check.ExpectedHash,
            }).ToArray()),
            ["cloneChecks"] = new JsonArray(passes[0].Clones.Select(clone => (JsonNode?)new JsonObject
            {
                ["frameIndex"] = clone.FrameIndex,
                ["ptsMs"] = clone.PtsMs,
                ["cloned"] = clone.Cloned,
                ["refCountAfterClone"] = clone.RefCountAfterClone,
                ["refCountBeforeRelease"] = clone.RefCountBeforeRelease,
                ["refCountAfterRelease"] = clone.RefCountAfterRelease,
            }).ToArray()),
            ["timelineSamples"] = timelineSamples,
        };
        File.WriteAllText(Path.Combine(outputDir, "determinism.json"), MetricsWriter.Serialize(report));
        return new List<string> { "output/determinism.json", "output/frame-metadata.csv", "output/timeline-map.csv" };
    }

    public static List<CheckResult> EvaluateChecks(List<PassResult> passes, PassResult? capture, List<SeekCheck> seekChecks, FrameTimeline timeline, double durationMs, int expectedPasses)
    {
        var checks = new List<CheckResult>
        {
            new() { Id = "runs-completed", Passed = passes.Count == expectedPasses, Detail = $"measured={passes.Count}/{expectedPasses}" },
        };
        if (passes.Count == 0) return checks;

        string counts = string.Join(",", passes.Select(pass => pass.Frames.Count));
        checks.Add(new CheckResult { Id = "frames-delivered", Passed = passes.All(pass => pass.Frames.Count > 0 && pass.Frames.Count == pass.FramesDelivered), Detail = $"hashed=[{counts}] delivered=[{string.Join(",", passes.Select(pass => pass.FramesDelivered))}]" });
        checks.Add(new CheckResult { Id = "no-drops", Passed = passes.All(pass => pass.FramesDropped == 0), Detail = $"dropped=[{string.Join(",", passes.Select(pass => pass.FramesDropped))}]" });
        checks.Add(new CheckResult { Id = "frames-consistent", Passed = passes.Select(pass => pass.Frames.Count).Distinct().Count() == 1, Detail = $"frames=[{counts}]" });
        int violations = passes.Sum(pass => CountPtsViolations(pass.Frames));
        checks.Add(new CheckResult { Id = "pts-monotonic", Passed = violations == 0, Detail = $"non-increasing PTS steps={violations}" });

        bool hashesEqual = passes.Count >= 2 && passes[0].Frames.Select(frame => frame.Hash).SequenceEqual(passes[1].Frames.Select(frame => frame.Hash));
        bool ptsEqual = passes.Count >= 2 && passes[0].Frames.Select(frame => frame.PtsMs).SequenceEqual(passes[1].Frames.Select(frame => frame.PtsMs));
        checks.Add(new CheckResult { Id = "repeat-hashes-identical", Passed = hashesEqual, Detail = hashesEqual ? "pass 1 and pass 2 hashes match frame by frame" : "hash sequences differ" });
        checks.Add(new CheckResult { Id = "repeat-pts-identical", Passed = ptsEqual, Detail = ptsEqual ? "pass 1 and pass 2 PTS sequences match" : "PTS sequences differ" });
        checks.Add(new CheckResult { Id = "seek-matches", Passed = seekChecks.Count > 0 && seekChecks.All(check => check.HashMatch), Detail = string.Join("; ", seekChecks.Select(check => $"{check.TargetMs:F0}ms->frame {check.SequentialIndex} match={check.HashMatch}")) });

        var clones = passes[0].Clones;
        bool clonesClosed = clones.Count >= 2 && clones.All(clone => clone.Cloned && clone.RefCountAfterClone >= 2 && clone.RefCountBeforeRelease >= 1 && clone.RefCountAfterRelease == 0);
        checks.Add(new CheckResult { Id = "refcount-closed", Passed = clonesClosed, Detail = string.Join("; ", clones.Select(clone => $"#{clone.FrameIndex}: clone={clone.Cloned} afterClone={clone.RefCountAfterClone} beforeRelease={clone.RefCountBeforeRelease} afterRelease={clone.RefCountAfterRelease}")) });

        if (capture is not null)
            checks.Add(new CheckResult { Id = "capture-frames-match", Passed = capture.Frames.Count == passes[0].Frames.Count, Detail = $"capture={capture.Frames.Count} measured=[{counts}]" });

        bool timelineOk = timeline.Count == passes[0].Frames.Count && passes[0].Frames.Count > 0;
        if (timelineOk)
        {
            foreach (FrameMetadata frame in passes[0].Frames)
            {
                if (timeline.MapTime(frame.PtsMs + 0.001) != frame.Index)
                {
                    timelineOk = false;
                    break;
                }
            }
            if (timelineOk && durationMs > 0 && timeline.MapTime(durationMs) != passes[0].Frames.Count - 1) timelineOk = false;
        }
        checks.Add(new CheckResult { Id = "timeline-mapping", Passed = timelineOk, Detail = timelineOk ? $"every frame start maps back to its own index ({timeline.Count} frames)" : "timeline mapping invariant failed" });
        return checks;
    }

    private static int CountPtsViolations(List<FrameMetadata> frames)
    {
        int violations = 0;
        for (int i = 1; i < frames.Count; i++)
            if (frames[i].PtsMs < frames[i - 1].PtsMs) violations++;
        return violations;
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        return new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
