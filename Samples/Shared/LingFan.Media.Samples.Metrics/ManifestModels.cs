using System.Text.Json.Nodes;

namespace LingFan.Media.Samples.Metrics;

/// <summary>manifest.json: identity, environment, input fingerprint, configuration and artifact index of one run bundle.</summary>
public sealed class ManifestDocument
{
    /// <summary>Schema version.</summary>
    public string SchemaVersion { get; set; } = MetricsSchema.Version;

    /// <summary>Document kind ("manifest").</summary>
    public string Kind { get; set; } = MetricsSchema.ManifestKind;

    /// <summary>Run identifier shared by all documents in the bundle.</summary>
    public string RunId { get; set; } = "";

    /// <summary>Sample identity.</summary>
    public SampleInfo Sample { get; set; } = new();

    /// <summary>Build configuration and revision information.</summary>
    public BuildInfo Build { get; set; } = new();

    /// <summary>Runtime and machine information.</summary>
    public RuntimeInfo Runtime { get; set; } = new();

    /// <summary>Input fingerprint and media properties.</summary>
    public InputInfo Input { get; set; } = new();

    /// <summary>Sample-specific configuration.</summary>
    public JsonObject Config { get; set; } = new();

    /// <summary>UTC start time.</summary>
    public DateTimeOffset StartedAtUtc { get; set; }

    /// <summary>UTC finish time.</summary>
    public DateTimeOffset FinishedAtUtc { get; set; }

    /// <summary>Paths of the produced artifacts, relative to the run bundle directory.</summary>
    public ArtifactsInfo Artifacts { get; set; } = new();
}

/// <summary>Identity of the sample that produced a bundle.</summary>
public sealed class SampleInfo
{
    /// <summary>Stable sample id, for example "harness.headless".</summary>
    public string Id { get; set; } = "";

    /// <summary>Human-readable sample name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Sample version.</summary>
    public string Version { get; set; } = "";
}

/// <summary>Build configuration of the sample process.</summary>
public sealed class BuildInfo
{
    /// <summary>"Debug" or "Release".</summary>
    public string Configuration { get; set; } = "";

    /// <summary>Source revision when supplied through LINGFAN_SAMPLE_COMMIT, otherwise null.</summary>
    public string? Commit { get; set; }

    /// <summary>Whether the working tree was dirty; null when unknown.</summary>
    public bool? Dirty { get; set; }
}

/// <summary>Runtime and machine environment.</summary>
public sealed class RuntimeInfo
{
    /// <summary>.NET runtime version.</summary>
    public string DotnetVersion { get; set; } = "";

    /// <summary>Operating system family: Windows, Linux or macOS.</summary>
    public string Os { get; set; } = "";

    /// <summary>Operating system description.</summary>
    public string OsVersion { get; set; } = "";

    /// <summary>Process architecture.</summary>
    public string Arch { get; set; } = "";

    /// <summary>CPU model when it can be read without native calls.</summary>
    public string? CpuModel { get; set; }

    /// <summary>Logical processor count visible to the process.</summary>
    public int LogicalCores { get; set; }

    /// <summary>Total memory available to the runtime in bytes.</summary>
    public long TotalMemoryBytes { get; set; }

    /// <summary>GPU list; empty when not collected.</summary>
    public List<GpuInfo> Gpus { get; set; } = new();
}

/// <summary>GPU information entry.</summary>
public sealed class GpuInfo
{
    /// <summary>Adapter name.</summary>
    public string? Name { get; set; }

    /// <summary>Graphics API.</summary>
    public string? Api { get; set; }

    /// <summary>Driver version.</summary>
    public string? Driver { get; set; }
}

/// <summary>Input fingerprint and media properties.</summary>
public sealed class InputInfo
{
    /// <summary>Repository-relative path, or just the file name for external inputs.</summary>
    public string Path { get; set; } = "";

    /// <summary>Lower-case SHA-256 of the input file.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Container format reported by the demuxer.</summary>
    public string? Container { get; set; }

    /// <summary>Video codec reported by the demuxer.</summary>
    public string? VideoCodec { get; set; }

    /// <summary>Frame width in pixels.</summary>
    public int? Width { get; set; }

    /// <summary>Frame height in pixels.</summary>
    public int? Height { get; set; }

    /// <summary>Nominal frame rate.</summary>
    public double? FrameRate { get; set; }

    /// <summary>Container duration in milliseconds.</summary>
    public double? DurationMs { get; set; }
}

/// <summary>Artifact paths relative to the run bundle directory.</summary>
public sealed class ArtifactsInfo
{
    /// <summary>Quantitative metrics document.</summary>
    public string MetricsJson { get; set; } = "metrics.json";

    /// <summary>Flat CSV export of the metrics.</summary>
    public string MetricsCsv { get; set; } = "metrics.csv";

    /// <summary>Human and AI readable digest.</summary>
    public string Digest { get; set; } = "digest.md";

    /// <summary>Labeled contact sheet of sampled frames.</summary>
    public string ContactSheet { get; set; } = "contact-sheet.png";

    /// <summary>Directory holding sampled frames and index.json.</summary>
    public string FramesDir { get; set; } = "frames";

    /// <summary>Filtered warning and error events.</summary>
    public string Logs { get; set; } = "logs/events.jsonl";

    /// <summary>Sample outputs such as result videos; empty when the sample produces none.</summary>
    public List<string> Outputs { get; set; } = new();
}
