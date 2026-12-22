using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Measurements of one effect run, including encoder output information.</summary>
internal sealed record EffectRunResult(
    double WallMs,
    double ThroughputFps,
    long FramesDelivered,
    long FramesDropped,
    long FramesOutput,
    long PeakWorkingSetBytes,
    long PeakManagedHeapBytes,
    List<double> FrameArrivalMs,
    List<double> ConvertMs,
    List<double> EffectMs,
    List<double> EncodeWriteMs,
    double EncodeFinalizeMs,
    string OutputDigest,
    string OutputRelativePath,
    InputInfo InputInfo);

/// <summary>Final status of one sample invocation.</summary>
internal sealed record RunSummary(string Status, int ExitCode, string? Error);
