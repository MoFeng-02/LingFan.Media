using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Bundle;

/// <summary>One sampled frame listed in frames/index.json.</summary>
public sealed class SampledFrameRecord
{
    /// <summary>Zero-based index of the frame in delivery order.</summary>
    public int Index { get; set; }

    /// <summary>Presentation timestamp in milliseconds.</summary>
    public double PtsMs { get; set; }

    /// <summary>Frame duration in milliseconds.</summary>
    public double DurationMs { get; set; }

    /// <summary>Why the frame was sampled: first, even or last.</summary>
    public string Reason { get; set; } = "";

    /// <summary>Optional variant label such as "input" or "output" when the same frame index has several images.</summary>
    public string? Variant { get; set; }

    /// <summary>PNG path relative to the run bundle directory.</summary>
    public string File { get; set; } = "";

    /// <summary>Lower-case SHA-256 of the PNG file.</summary>
    public string Sha256 { get; set; } = "";
}

/// <summary>One filtered warning or error event written to logs/events.jsonl.</summary>
public sealed class LogEventRecord
{
    /// <summary>UTC event time.</summary>
    public DateTimeOffset TimestampUtc { get; set; }

    /// <summary>warning or error.</summary>
    public string Level { get; set; } = "";

    /// <summary>Event category.</summary>
    public string Category { get; set; } = "";

    /// <summary>Event message.</summary>
    public string Message { get; set; } = "";
}

/// <summary>Creates and finalizes one run bundle directory.</summary>
public sealed class RunBundle
{
    /// <summary>Creates the bundle directory layout for a sample and build configuration.</summary>
    public RunBundle(string sampleId, string configuration, string? artifactsRoot = null)
    {
        SampleId = sampleId;
        Configuration = configuration;
        RunId = RunIdGenerator.Create();
        string root = WorkspacePaths.ResolveArtifactsRoot(artifactsRoot);
        RunDirectory = Path.Combine(root, sampleId, configuration, RunId);
        FramesDirectory = Path.Combine(RunDirectory, "frames");
        LogsDirectory = Path.Combine(RunDirectory, "logs");
        OutputDirectory = Path.Combine(RunDirectory, "output");
        StartedAtUtc = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(FramesDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(OutputDirectory);
    }

    /// <summary>Stable sample id.</summary>
    public string SampleId { get; }

    /// <summary>Build configuration.</summary>
    public string Configuration { get; }

    /// <summary>Unique run id.</summary>
    public string RunId { get; }

    /// <summary>Absolute path of the run bundle directory.</summary>
    public string RunDirectory { get; }

    /// <summary>Directory for sampled frame PNGs and index.json.</summary>
    public string FramesDirectory { get; }

    /// <summary>Directory for filtered events.</summary>
    public string LogsDirectory { get; }

    /// <summary>Directory for sample outputs.</summary>
    public string OutputDirectory { get; }

    /// <summary>UTC time the bundle was created.</summary>
    public DateTimeOffset StartedAtUtc { get; }

    /// <summary>Labeled contact sheet path.</summary>
    public string ContactSheetPath => Path.Combine(RunDirectory, "contact-sheet.png");

    /// <summary>Digest path.</summary>
    public string DigestPath => Path.Combine(RunDirectory, "digest.md");

    /// <summary>Sampled frames collected during this run.</summary>
    public List<SampledFrameRecord> SampledFrames { get; } = new();

    /// <summary>Filtered warning and error events collected during this run.</summary>
    public List<LogEventRecord> LogEvents { get; } = new();

    /// <summary>Writes a sampled frame PNG and records its metadata.</summary>
    /// <param name="frameIndex">Zero-based frame index in delivery order.</param>
    /// <param name="pts">Presentation timestamp.</param>
    /// <param name="duration">Frame duration as reported by the backend; may be zero.</param>
    /// <param name="reason">Sampling reason: first, even or last.</param>
    /// <param name="image">RGBA32 image to encode.</param>
    /// <param name="variant">Optional variant label such as "input" or "output".</param>
    public void WriteSampleFrame(int frameIndex, TimeSpan pts, TimeSpan duration, string reason, RgbaImage image, string? variant = null)
    {
        string suffix = string.IsNullOrEmpty(variant) ? "" : "_" + variant;
        string name = $"frame-{frameIndex:D6}_{reason}{suffix}.png";
        string path = Path.Combine(FramesDirectory, name);
        PngWriter.EncodeRgba(path, image.Width, image.Height, image.Pixels);
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        SampledFrames.Add(new SampledFrameRecord
        {
            Index = frameIndex,
            PtsMs = pts.TotalMilliseconds,
            DurationMs = duration.TotalMilliseconds,
            Reason = reason,
            Variant = variant,
            File = "frames/" + name,
            Sha256 = sha,
        });
    }

    /// <summary>Adds a warning or error event; info events are intentionally not stored.</summary>
    public void AddLog(string level, string category, string message)
    {
        LogEvents.Add(new LogEventRecord
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Category = category,
            Message = message,
        });
    }

    /// <summary>Writes manifest, metrics, CSV, frame index, filtered logs and digest.</summary>
    public void Finish(ManifestDocument manifest, MetricsDocument metrics)
    {
        manifest.RunId = RunId;
        manifest.StartedAtUtc = StartedAtUtc;
        if (manifest.FinishedAtUtc == default) manifest.FinishedAtUtc = DateTimeOffset.UtcNow;

        File.WriteAllText(Path.Combine(RunDirectory, "manifest.json"), MetricsWriter.Serialize(manifest));
        MetricsWriter.WriteMetrics(RunDirectory, metrics);
        File.WriteAllText(Path.Combine(FramesDirectory, "index.json"), MetricsWriter.Serialize(SampledFrames));

        var logs = new StringBuilder();
        foreach (LogEventRecord entry in LogEvents)
            logs.Append(JsonSerializer.Serialize(entry, JsonDefaults.Compact)).Append('\n');
        File.WriteAllText(Path.Combine(LogsDirectory, "events.jsonl"), logs.ToString());

        File.WriteAllText(DigestPath, DigestWriter.Build(manifest, metrics, SampledFrames.Count, LogEvents.Count));
    }
}
