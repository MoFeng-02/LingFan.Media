using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LingFan.Media.Samples.Metrics;

/// <summary>Writes manifest.json, metrics.json and the flat metrics.csv derived from them.</summary>
public static class MetricsWriter
{
    /// <summary>Serializes a document with the shared indented JSON options.</summary>
    public static string Serialize<T>(T document) => JsonSerializer.Serialize(document, JsonDefaults.Indented);

    /// <summary>Writes manifest.json.</summary>
    public static void WriteManifest(string path, ManifestDocument manifest) => File.WriteAllText(path, Serialize(manifest));

    /// <summary>Writes metrics.json and metrics.csv into the run bundle directory.</summary>
    public static void WriteMetrics(string bundleDirectory, MetricsDocument metrics)
    {
        File.WriteAllText(Path.Combine(bundleDirectory, "metrics.json"), Serialize(metrics));
        File.WriteAllText(Path.Combine(bundleDirectory, "metrics.csv"), BuildCsv(metrics));
    }

    /// <summary>Builds the flat CSV export; one row per measured run with fixed core columns.</summary>
    public static string BuildCsv(MetricsDocument metrics)
    {
        var sb = new StringBuilder();
        sb.Append("run_index,wall_ms,throughput_fps,frames_decoded,frames_delivered,frames_dropped,frames_output,");
        sb.Append("peak_working_set_bytes,peak_managed_heap_bytes,frame_arrival_p50_ms,frame_arrival_p95_ms,");
        sb.Append("effect_p50_ms,effect_p95_ms,encode_ms\n");

        foreach (RunMetrics run in metrics.Runs)
        {
            sb.Append(run.Index.ToString(CultureInfo.InvariantCulture)).Append(',');
            sb.Append(InvariantFormat.Number(run.WallMs)).Append(',');
            sb.Append(InvariantFormat.Number(run.ThroughputFps)).Append(',');
            sb.Append(run.FramesDecoded.HasValue ? InvariantFormat.Integer(run.FramesDecoded.Value) : "").Append(',');
            sb.Append(InvariantFormat.Integer(run.FramesDelivered)).Append(',');
            sb.Append(InvariantFormat.Integer(run.FramesDropped)).Append(',');
            sb.Append(InvariantFormat.Integer(run.FramesOutput)).Append(',');
            sb.Append(InvariantFormat.Integer(run.PeakWorkingSetBytes)).Append(',');
            sb.Append(InvariantFormat.Integer(run.PeakManagedHeapBytes)).Append(',');
            sb.Append(Stage(run, "frameArrival", s => s.P50)).Append(',');
            sb.Append(Stage(run, "frameArrival", s => s.P95)).Append(',');
            sb.Append(Stage(run, "effect", s => s.P50)).Append(',');
            sb.Append(Stage(run, "effect", s => s.P95)).Append(',');
            sb.Append(Stage(run, "encode", s => s.Mean)).Append('\n');
        }
        return sb.ToString();
    }

    private static string Stage(RunMetrics run, string name, Func<StageStats, double> selector)
    {
        return run.StagesMs.TryGetValue(name, out StageStats? stats)
            ? InvariantFormat.Number(selector(stats))
            : "";
    }
}
