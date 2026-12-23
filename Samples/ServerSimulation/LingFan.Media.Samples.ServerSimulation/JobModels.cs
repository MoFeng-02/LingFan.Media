using LingFan.Media.Samples.ServerSimulation.Contracts;

namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Outcome of one processed job.</summary>
internal sealed record JobProcessResult(double WallMs, long FramesDelivered, long FramesOutput, long FramesDropped, long OutputBytes);

/// <summary>Thread-safe mutable state of one job.</summary>
internal sealed class JobRecord
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cts;
    private string _state = "queued";
    private double _progress;
    private string? _error;
    private double? _queueWaitMs;
    private double? _wallMs;
    private long _framesDelivered;
    private long _framesOutput;
    private long _framesDropped;
    private long _outputBytes;
    private DateTimeOffset? _startedAtUtc;
    private DateTimeOffset? _finishedAtUtc;

    public JobRecord(string id, JobRequestDto request, string inputPath, string outputPath, CancellationToken shutdownToken)
    {
        Id = id;
        Request = request;
        InputPath = inputPath;
        OutputPath = outputPath;
        CreatedAtUtc = DateTimeOffset.UtcNow;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
    }

    public string Id { get; }
    public JobRequestDto Request { get; }
    public string InputPath { get; }
    public string OutputPath { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public CancellationToken CancellationToken => _cts.Token;

    public void RequestCancel()
    {
        lock (_gate)
        {
            if (_state is not ("queued" or "running")) return;
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    public void MarkStarted()
    {
        lock (_gate)
        {
            _state = "running";
            _startedAtUtc = DateTimeOffset.UtcNow;
            _queueWaitMs = (_startedAtUtc.Value - CreatedAtUtc).TotalMilliseconds;
        }
    }

    public void ReportProgress(double fraction, long framesDelivered)
    {
        lock (_gate)
        {
            if (_state != "running") return;
            _progress = Math.Clamp(fraction, 0.0, 1.0);
            _framesDelivered = framesDelivered;
        }
    }

    public void MarkSucceeded(JobProcessResult result)
    {
        lock (_gate)
        {
            _state = "succeeded";
            _wallMs = result.WallMs;
            _framesDelivered = result.FramesDelivered;
            _framesOutput = result.FramesOutput;
            _framesDropped = result.FramesDropped;
            _outputBytes = result.OutputBytes;
            _progress = 1.0;
            _finishedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public void MarkFailed(string error)
    {
        lock (_gate)
        {
            _state = "failed";
            _error = error;
            _wallMs = ElapsedSinceStartMs();
            _finishedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public void MarkCancelled()
    {
        lock (_gate)
        {
            _state = "cancelled";
            _wallMs = ElapsedSinceStartMs();
            _finishedAtUtc = DateTimeOffset.UtcNow;
        }
    }

    public JobStatusDto ToDto()
    {
        lock (_gate)
        {
            return new JobStatusDto
            {
                JobId = Id,
                State = _state,
                Progress = _progress,
                Error = _error,
                QueueWaitMs = _queueWaitMs,
                WallMs = _wallMs,
                FramesDelivered = _framesDelivered,
                FramesOutput = _framesOutput,
                FramesDropped = _framesDropped,
                OutputBytes = _outputBytes,
                CreatedAtUtc = CreatedAtUtc,
                StartedAtUtc = _startedAtUtc,
                FinishedAtUtc = _finishedAtUtc,
            };
        }
    }

    public void DisposeCts() => _cts.Dispose();

    private double? ElapsedSinceStartMs() => _startedAtUtc.HasValue ? (DateTimeOffset.UtcNow - _startedAtUtc.Value).TotalMilliseconds : null;
}
