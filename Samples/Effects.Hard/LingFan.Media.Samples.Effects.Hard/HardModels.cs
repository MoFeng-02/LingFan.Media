using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Effects.Hard;

/// <summary>Process-level outcome of one sample invocation.</summary>
internal sealed record RunSummary(string Status, int ExitCode, string? Error);

/// <summary>Clone accounting of one decoded frame resource held across callbacks.</summary>
internal sealed record CloneLedgerEntry(int FrameIndex, double PtsMs, int RefAfterClone, int RefAfterRelease, int RefAfterPlayerDispose);

/// <summary>Outcome of one interpolation pipeline run.</summary>
internal sealed class HardRunResult
{
    public double WallMs { get; init; }
    public double ThroughputFps { get; init; }
    public double OutputThroughputFps { get; init; }
    public long FramesDelivered { get; init; }
    public long FramesDropped { get; init; }
    public long FramesOutput { get; init; }
    public long InterpolatedFrames { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public long PeakManagedHeapBytes { get; init; }
    public double OutputFrameRate { get; init; }
    public List<double> FrameArrivalMs { get; init; } = new();
    public List<double> ConvertMs { get; init; } = new();
    public List<double> EstimateMs { get; init; } = new();
    public List<double> InterpolateMs { get; init; } = new();
    public List<double> EncodeWriteMs { get; init; } = new();
    public double EncodeFinalizeMs { get; init; }
    public string OutputDigest { get; init; } = "";
    public string RelativeOutput { get; init; } = "";
    public InputInfo? InputInfo { get; init; }
    public List<CloneLedgerEntry> CloneLedger { get; init; } = new();
    public int CloneFailures { get; init; }
}
