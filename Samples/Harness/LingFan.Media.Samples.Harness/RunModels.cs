using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Harness;

/// <summary>Measurements of one decode run.</summary>
internal sealed record RunResult(
    double WallMs,
    double ThroughputFps,
    long FramesDelivered,
    long FramesDropped,
    long FramesOutput,
    long PeakWorkingSetBytes,
    long PeakManagedHeapBytes,
    List<double> FrameArrivalMs,
    InputInfo InputInfo);

/// <summary>Final status of one sample invocation.</summary>
internal sealed record RunSummary(string Status, int ExitCode, string? Error);
