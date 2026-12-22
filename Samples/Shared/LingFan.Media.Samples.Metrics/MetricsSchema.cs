namespace LingFan.Media.Samples.Metrics;

/// <summary>
/// Version and fixed identifiers shared by the sample metrics documents and CSV export.
/// </summary>
public static class MetricsSchema
{
    /// <summary>Schema version written to manifest.json and metrics.json.</summary>
    public const string Version = "1.0";

    /// <summary>Document kind of manifest.json.</summary>
    public const string ManifestKind = "manifest";

    /// <summary>Document kind of metrics.json.</summary>
    public const string MetricsKind = "metrics";

    /// <summary>Every measured run completed and all checks passed.</summary>
    public const string StatusPassed = "passed";

    /// <summary>Runs completed but at least one check failed.</summary>
    public const string StatusFailed = "failed";

    /// <summary>The run aborted with an exception.</summary>
    public const string StatusError = "error";
}
