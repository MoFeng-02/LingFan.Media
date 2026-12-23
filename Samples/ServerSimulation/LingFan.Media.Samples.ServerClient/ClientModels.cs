using System.Text.Json.Nodes;

namespace LingFan.Media.Samples.ServerClient;

/// <summary>Options for driving one or more simulated client scenarios against a server URL.</summary>
public sealed class ClientScenarioOptions
{
    public required string BaseAddress { get; init; }
    public string MediaName { get; init; } = "avsync_counter_12s_1080p30_h264_aac.mp4";
    public int Concurrency { get; init; } = 3;
    public double SoakSeconds { get; init; } = 20;
    public string? OutputDirectory { get; init; }
    public double Brightness { get; init; } = 0.08;
    public double Contrast { get; init; } = 1.15;
    public double Saturation { get; init; } = 0.85;
}

/// <summary>One assertion produced by a simulated scenario.</summary>
public sealed record ScenarioCheck(string Id, bool Passed, string Detail);

/// <summary>Client-side summary of one server job.</summary>
public sealed class ScenarioJobSummary
{
    public string JobId { get; set; } = "";
    public string State { get; set; } = "";
    public double? WallMs { get; set; }
    public double? QueueWaitMs { get; set; }
    public long FramesDelivered { get; set; }
    public long FramesOutput { get; set; }
    public long FramesDropped { get; set; }
    public long OutputBytes { get; set; }
    public string? Error { get; set; }
    public string? DownloadedResult { get; set; }
    public string? DownloadedResultPath { get; set; }
}

/// <summary>Result of one simulated client scenario.</summary>
public sealed record ScenarioResult
{
    public string Scenario { get; init; } = "";
    public double WallMs { get; init; }
    public List<ScenarioCheck> Checks { get; init; } = new();
    public List<ScenarioJobSummary> Jobs { get; init; } = new();
    public string? RepresentativeJobId { get; init; }
    public string? RepresentativeResultPath { get; init; }
    public long PeakWorkingSetBytes { get; init; }
    public long PeakManagedHeapBytes { get; init; }
    public JsonObject Extra { get; init; } = new();
}

/// <summary>Names of the built-in simulated scenarios.</summary>
public static class ScenarioNames
{
    public const string Smoke = "smoke";
    public const string Concurrency = "concurrency";
    public const string SlowClient = "slow-client";
    public const string Cancel = "cancel";
    public const string Disconnect = "disconnect";
    public const string Soak = "soak";
    public const string BadInput = "bad-input";

    public static readonly string[] All = { Smoke, Concurrency, SlowClient, Cancel, Disconnect, Soak, BadInput };
}
