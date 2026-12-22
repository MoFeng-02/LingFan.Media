using LingFan.Media.Samples.Metrics;

namespace LingFan.Media.Samples.DeterministicFrames;

/// <summary>Reference-count observation for one cloned frame.</summary>
internal sealed record CloneRecord(
    int FrameIndex,
    double PtsMs,
    bool Cloned,
    int RefCountAfterClone,
    int RefCountBeforeRelease,
    int RefCountAfterRelease);

/// <summary>Result of one sequential decode pass.</summary>
internal sealed record PassResult(
    double WallMs,
    double ThroughputFps,
    long FramesDelivered,
    long FramesDropped,
    long PeakWorkingSetBytes,
    long PeakManagedHeapBytes,
    List<double> FrameArrivalMs,
    List<double> HashMs,
    List<FrameMetadata> Frames,
    List<CloneRecord> Clones,
    InputInfo InputInfo);

/// <summary>Result of one seek-and-roll-forward comparison.</summary>
internal sealed record SeekCheck(
    double TargetMs,
    double FoundPtsMs,
    int SequentialIndex,
    bool HashMatch,
    string FoundHash,
    string ExpectedHash);

/// <summary>Final status of one sample invocation.</summary>
internal sealed record RunSummary(string Status, int ExitCode, string? Error);
