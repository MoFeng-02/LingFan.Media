using System.Text.Encodings.Web;
using System.Text.Json;

namespace LingFan.Media.Samples.ServerSimulation.Contracts;

/// <summary>Request body of POST /jobs.</summary>
public sealed class JobRequestDto
{
    /// <summary>Media file name inside the server media directory.</summary>
    public string? Input { get; set; }

    /// <summary>Effect id; "color-grade" is the supported value.</summary>
    public string? Effect { get; set; } = "color-grade";

    /// <summary>Normalized brightness offset.</summary>
    public double Brightness { get; set; } = 0.08;

    /// <summary>Contrast multiplier around mid-grey.</summary>
    public double Contrast { get; set; } = 1.15;

    /// <summary>Saturation multiplier around luma.</summary>
    public double Saturation { get; set; } = 0.85;
}

/// <summary>Response body of POST /jobs (202 Accepted).</summary>
public sealed class JobAcceptedDto
{
    /// <summary>Identifier used to query, cancel or download the job.</summary>
    public string JobId { get; set; } = "";
}

/// <summary>Job state snapshot returned by GET /jobs/{id}.</summary>
public sealed class JobStatusDto
{
    /// <summary>Job identifier.</summary>
    public string JobId { get; set; } = "";

    /// <summary>One of queued, running, succeeded, failed or cancelled.</summary>
    public string State { get; set; } = "queued";

    /// <summary>Approximate progress in the range 0..1 while running.</summary>
    public double Progress { get; set; }

    /// <summary>Error message when the job failed.</summary>
    public string? Error { get; set; }

    /// <summary>Time spent waiting for a worker slot, in milliseconds.</summary>
    public double? QueueWaitMs { get; set; }

    /// <summary>Total job wall time from start to completion, in milliseconds.</summary>
    public double? WallMs { get; set; }

    /// <summary>Frames delivered by the decode pipeline.</summary>
    public long FramesDelivered { get; set; }

    /// <summary>Frames written to the encoder.</summary>
    public long FramesOutput { get; set; }

    /// <summary>Frames reported dropped by the player.</summary>
    public long FramesDropped { get; set; }

    /// <summary>Size of the produced video file in bytes.</summary>
    public long OutputBytes { get; set; }

    /// <summary>UTC creation time.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; }

    /// <summary>UTC start time.</summary>
    public DateTimeOffset? StartedAtUtc { get; set; }

    /// <summary>UTC finish time.</summary>
    public DateTimeOffset? FinishedAtUtc { get; set; }
}

/// <summary>Response body of GET /health.</summary>
public sealed class HealthDto
{
    /// <summary>Server status string; "ok" when serving.</summary>
    public string Status { get; set; } = "ok";

    /// <summary>Seconds since the server started.</summary>
    public double UptimeSec { get; set; }

    /// <summary>Jobs currently executing.</summary>
    public int ActiveJobs { get; set; }

    /// <summary>Jobs waiting for a worker slot.</summary>
    public int QueuedJobs { get; set; }

    /// <summary>Server process working set in bytes at snapshot time.</summary>
    public long WorkingSetBytes { get; set; }

    /// <summary>Managed heap in bytes at snapshot time.</summary>
    public long ManagedHeapBytes { get; set; }
}

/// <summary>Response body of GET /metrics.</summary>
public sealed class ServerMetricsDto
{
    /// <summary>Jobs submitted since start.</summary>
    public int TotalSubmitted { get; set; }

    /// <summary>Jobs that succeeded.</summary>
    public int Succeeded { get; set; }

    /// <summary>Jobs that failed.</summary>
    public int Failed { get; set; }

    /// <summary>Jobs that were cancelled.</summary>
    public int Cancelled { get; set; }

    /// <summary>Jobs currently executing.</summary>
    public int ActiveJobs { get; set; }

    /// <summary>Jobs waiting for a worker slot.</summary>
    public int QueuedJobs { get; set; }

    /// <summary>Highest number of simultaneously active jobs observed by the server.</summary>
    public int PeakActiveJobs { get; set; }

    /// <summary>Total frames delivered across succeeded jobs.</summary>
    public long TotalFramesDelivered { get; set; }

    /// <summary>Total frames written to encoders across succeeded jobs.</summary>
    public long TotalFramesOutput { get; set; }

    /// <summary>Total output bytes across succeeded jobs.</summary>
    public long TotalOutputBytes { get; set; }

    /// <summary>Server process working set in bytes at snapshot time.</summary>
    public long WorkingSetBytes { get; set; }

    /// <summary>Managed heap in bytes at snapshot time.</summary>
    public long ManagedHeapBytes { get; set; }

    /// <summary>Current snapshot of all jobs.</summary>
    public List<JobStatusDto> Jobs { get; set; } = new();
}

/// <summary>Shared JSON options for the simulated server API.</summary>
public static class ServerJson
{
    /// <summary>camelCase, case-insensitive reads and unescaped non-ASCII text.</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
