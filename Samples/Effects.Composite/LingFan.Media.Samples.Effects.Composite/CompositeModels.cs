using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Process-level outcome of one sample invocation.</summary>
internal sealed record RunSummary(string Status, int ExitCode, string? Error);

/// <summary>Clone accounting of one decoded frame resource.</summary>
internal sealed record CloneLedgerEntry(int FrameIndex, double PtsMs, int RefAfterClone, int RefAfterRelease, int RefAfterPlayerDispose);

/// <summary>Decoded foreground input prepared for the picture-in-picture inset.</summary>
internal sealed class ForegroundDecodeResult
{
    public List<TimeSpan> Timestamps { get; } = new();
    public List<RgbaImage> Thumbnails { get; } = new();
    public List<CloneLedgerEntry> CloneLedger { get; } = new();
    public InputInfo? InputInfo { get; set; }
    public double DecodeMs { get; set; }
    public int CloneFailures { get; set; }
}

/// <summary>Outcome of one composite pipeline run.</summary>
internal sealed class CompositeRunResult
{
    public double WallMs { get; init; }
    public double ThroughputFps { get; init; }
    public long FramesDelivered { get; init; }
    public long FramesDropped { get; init; }
    public long FramesOutput { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public long PeakManagedHeapBytes { get; init; }
    public List<double> FrameArrivalMs { get; init; } = new();
    public List<double> ConvertMs { get; init; } = new();
    public List<double> GradeMs { get; init; } = new();
    public List<double> BlurMs { get; init; } = new();
    public List<double> VignetteMs { get; init; } = new();
    public List<double> OverlayMs { get; init; } = new();
    public List<double> EncodeWriteMs { get; init; } = new();
    public double EncodeFinalizeMs { get; init; }
    public string OutputDigest { get; init; } = "";
    public string RelativeOutput { get; init; } = "";
    public InputInfo? InputInfo { get; init; }
    public InputInfo? ForegroundInfo { get; init; }
    public double ForegroundDecodeMs { get; init; }
    public int ForegroundFrames { get; init; }
    public long ForegroundMatchedFrames { get; init; }
    public double MaxForegroundPtsDistanceMs { get; init; }
    public List<CloneLedgerEntry> MainCloneLedger { get; init; } = new();
    public List<CloneLedgerEntry> ForegroundCloneLedger { get; init; } = new();
    public int MainCloneFailures { get; init; }
    public int ForegroundCloneFailures { get; init; }
}
