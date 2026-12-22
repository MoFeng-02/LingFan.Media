using System.Globalization;
using System.Text;
using System.Text.Json;
using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Bundle;

/// <summary>Builds digest.md, the first entry point for humans and vision models reading a run bundle.</summary>
public static class DigestWriter
{
    /// <summary>Builds the digest markdown for a completed run bundle.</summary>
    public static string Build(ManifestDocument manifest, MetricsDocument metrics, int sampledFrameCount, int logEventCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Run Digest: {manifest.Sample.Id}");
        sb.AppendLine();
        sb.AppendLine($"- Run ID: `{manifest.RunId}`");
        sb.AppendLine($"- Sample: `{manifest.Sample.Id}` ({manifest.Sample.Name}) v{manifest.Sample.Version}");
        sb.AppendLine($"- Configuration: {manifest.Build.Configuration}");
        sb.AppendLine($"- Status: **{metrics.Status}** (exit code {metrics.ExitCode})");
        if (!string.IsNullOrEmpty(metrics.Error)) sb.AppendLine($"- Error: {metrics.Error}");
        sb.AppendLine($"- Started (UTC): {manifest.StartedAtUtc:O}");
        sb.AppendLine($"- Finished (UTC): {manifest.FinishedAtUtc:O}");
        sb.AppendLine();

        sb.AppendLine("## Environment");
        sb.AppendLine();
        sb.AppendLine($"- .NET: {manifest.Runtime.DotnetVersion}");
        sb.AppendLine($"- OS: {manifest.Runtime.Os} ({manifest.Runtime.OsVersion})");
        sb.AppendLine($"- Architecture: {manifest.Runtime.Arch}");
        sb.AppendLine($"- CPU: {manifest.Runtime.CpuModel ?? "unknown"} ({manifest.Runtime.LogicalCores} logical cores)");
        sb.AppendLine($"- Total memory (runtime view): {manifest.Runtime.TotalMemoryBytes} bytes");
        sb.AppendLine();

        sb.AppendLine("## Input");
        sb.AppendLine();
        sb.AppendLine($"- Path: {manifest.Input.Path}");
        sb.AppendLine($"- SHA-256: {manifest.Input.Sha256}");
        sb.AppendLine($"- Container: {manifest.Input.Container ?? "unknown"}");
        sb.AppendLine($"- Video codec: {manifest.Input.VideoCodec ?? "unknown"}");
        sb.AppendLine($"- Size: {(manifest.Input.Width.HasValue && manifest.Input.Height.HasValue ? $"{manifest.Input.Width}x{manifest.Input.Height}" : "unknown")}");
        sb.AppendLine($"- Frame rate: {(manifest.Input.FrameRate.HasValue ? Fmt(manifest.Input.FrameRate.Value) : "unknown")}");
        sb.AppendLine($"- Duration (ms): {(manifest.Input.DurationMs.HasValue ? Fmt(manifest.Input.DurationMs.Value) : "unknown")}");
        sb.AppendLine();

        sb.AppendLine("## Configuration");
        sb.AppendLine();
        sb.AppendLine("```json");
        sb.AppendLine(JsonSerializer.Serialize(manifest.Config, JsonDefaults.Indented));
        sb.AppendLine("```");
        sb.AppendLine();

        sb.AppendLine("## Headline metrics");
        sb.AppendLine();
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Runs (warmup / measured) | {metrics.Measurement.WarmupRuns} / {metrics.Measurement.MeasuredRuns} |");
        sb.AppendLine($"| Wall time median (ms) | {Fmt(metrics.Aggregate.WallMs.Median)} |");
        sb.AppendLine($"| Throughput median (fps) | {Fmt(metrics.Aggregate.ThroughputFps.Median)} |");
        sb.AppendLine($"| Frames delivered (median) | {metrics.Aggregate.FramesDelivered} |");
        sb.AppendLine($"| Frames dropped (median) | {metrics.Aggregate.FramesDropped} |");
        sb.AppendLine($"| Frames output (median) | {metrics.Aggregate.FramesOutput} |");
        sb.AppendLine($"| Peak working set (bytes) | {metrics.Aggregate.PeakWorkingSetBytes} |");
        sb.AppendLine($"| Peak managed heap (bytes) | {metrics.Aggregate.PeakManagedHeapBytes} |");
        sb.AppendLine();

        if (metrics.Runs.Count > 0)
        {
            sb.AppendLine("## Per-run measurements");
            sb.AppendLine();
            sb.AppendLine("| Run | Wall ms | Throughput fps | Delivered | Dropped | Output | Peak working set |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (RunMetrics run in metrics.Runs)
            {
                sb.AppendLine($"| {run.Index} | {Fmt(run.WallMs)} | {Fmt(run.ThroughputFps)} | {run.FramesDelivered} | {run.FramesDropped} | {run.FramesOutput} | {run.PeakWorkingSetBytes} |");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Checks");
        sb.AppendLine();
        if (metrics.Checks.Count == 0)
        {
            sb.AppendLine("- (none)");
        }
        else
        {
            foreach (CheckResult check in metrics.Checks)
                sb.AppendLine($"- [{(check.Passed ? "x" : " ")}] `{check.Id}`: {check.Detail}");
        }
        sb.AppendLine();

        sb.AppendLine("## Warnings and errors");
        sb.AppendLine();
        sb.AppendLine($"- Filtered events in logs/events.jsonl: {logEventCount}");
        sb.AppendLine();

        sb.AppendLine("## Artifacts");
        sb.AppendLine();
        sb.AppendLine($"- manifest.json, metrics.json, metrics.csv, digest.md");
        sb.AppendLine($"- contact-sheet.png ({sampledFrameCount} sampled frames)");
        sb.AppendLine($"- frames/index.json and frames/*.png");
        sb.AppendLine($"- logs/events.jsonl");
        if (manifest.Artifacts.Outputs.Count > 0)
            sb.AppendLine($"- outputs: {string.Join(", ", manifest.Artifacts.Outputs)}");
        sb.AppendLine();

        sb.AppendLine("## Reading order for AI analysis");
        sb.AppendLine();
        sb.AppendLine("1. Read this digest and manifest.json.");
        sb.AppendLine("2. Look at contact-sheet.png for visual state.");
        sb.AppendLine("3. Open metrics.json or metrics.csv for numbers; inspect frames/index.json for sampled frame metadata.");
        sb.AppendLine("4. Drill into frames/*.png or logs/events.jsonl only when a specific anomaly needs evidence.");
        sb.AppendLine("5. AI findings are explanations; pass or fail is decided by the checks above.");
        return sb.ToString();
    }

    private static string Fmt(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
