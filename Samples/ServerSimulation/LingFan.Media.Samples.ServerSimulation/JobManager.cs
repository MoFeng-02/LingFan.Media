using System.Collections.Concurrent;
using System.Diagnostics;
using LingFan.Media.Samples.ServerSimulation.Contracts;

namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Owns the job table, worker slots and server counters; every job runs with its own player session.</summary>
internal sealed class JobManager : IAsyncDisposable
{
    private readonly ServerOptions _options;
    private readonly JobProcessor _processor;
    private readonly ConcurrentDictionary<string, JobRecord> _jobs = new();
    private readonly ConcurrentBag<Task> _workers = new();
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Process _process = Process.GetCurrentProcess();
    private int _totalSubmitted;
    private int _succeeded;
    private int _failed;
    private int _cancelled;
    private int _active;
    private int _queued;
    private int _peakActive;
    private long _totalFramesDelivered;
    private long _totalFramesOutput;
    private long _totalOutputBytes;

    public JobManager(ServerOptions options, JobProcessor processor)
    {
        _options = options;
        _processor = processor;
        _slots = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
    }

    public string? ResolveMediaPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0 || name.Contains("..", StringComparison.Ordinal)) return null;
        string root = Path.GetFullPath(_options.MediaDirectory);
        string path = Path.GetFullPath(Path.Combine(root, name));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(path) ? path : null;
    }

    public JobStatusDto? Get(string id) => _jobs.TryGetValue(id, out JobRecord? job) ? job.ToDto() : null;

    public string? GetOutputPath(string id)
    {
        if (!_jobs.TryGetValue(id, out JobRecord? job)) return null;
        return job.ToDto().State == "succeeded" && File.Exists(job.OutputPath) ? job.OutputPath : null;
    }

    public HealthDto GetHealth() => new()
    {
        Status = "ok",
        UptimeSec = (DateTimeOffset.UtcNow - _startedAt).TotalSeconds,
        ActiveJobs = Volatile.Read(ref _active),
        QueuedJobs = Volatile.Read(ref _queued),
        WorkingSetBytes = _process.WorkingSet64,
        ManagedHeapBytes = GC.GetTotalMemory(false),
    };

    public ServerMetricsDto GetMetrics()
    {
        var metrics = new ServerMetricsDto
        {
            TotalSubmitted = Volatile.Read(ref _totalSubmitted),
            Succeeded = Volatile.Read(ref _succeeded),
            Failed = Volatile.Read(ref _failed),
            Cancelled = Volatile.Read(ref _cancelled),
            ActiveJobs = Volatile.Read(ref _active),
            QueuedJobs = Volatile.Read(ref _queued),
            PeakActiveJobs = Volatile.Read(ref _peakActive),
            TotalFramesDelivered = Interlocked.Read(ref _totalFramesDelivered),
            TotalFramesOutput = Interlocked.Read(ref _totalFramesOutput),
            TotalOutputBytes = Interlocked.Read(ref _totalOutputBytes),
            WorkingSetBytes = _process.WorkingSet64,
            ManagedHeapBytes = GC.GetTotalMemory(false),
        };
        foreach (JobRecord job in _jobs.Values) metrics.Jobs.Add(job.ToDto());
        metrics.Jobs.Sort((a, b) => a.CreatedAtUtc.CompareTo(b.CreatedAtUtc));
        return metrics;
    }

    public JobAcceptedDto? Submit(JobRequestDto? request, out string? error)
    {
        error = null;
        if (request is null) { error = "request body is required"; return null; }
        if (string.IsNullOrWhiteSpace(request.Input)) { error = "input is required"; return null; }
        string? mediaPath = ResolveMediaPath(request.Input);
        if (mediaPath is null) { error = $"unknown media: {request.Input}"; return null; }
        string effect = string.IsNullOrWhiteSpace(request.Effect) ? "color-grade" : request.Effect;
        if (!string.Equals(effect, "color-grade", StringComparison.OrdinalIgnoreCase))
        {
            error = $"unsupported effect: {effect}";
            return null;
        }
        if (!double.IsFinite(request.Brightness) || !double.IsFinite(request.Contrast) || !double.IsFinite(request.Saturation))
        {
            error = "effect parameters must be finite numbers";
            return null;
        }

        string id = Guid.NewGuid().ToString("N")[..12];
        string output = Path.Combine(_options.JobsDirectory, id + ".mp4");
        var record = new JobRecord(id, request, mediaPath, output, _shutdown.Token);
        _jobs[id] = record;
        Interlocked.Increment(ref _totalSubmitted);
        Interlocked.Increment(ref _queued);
        Task worker = Task.Run(() => RunJobAsync(record));
        _workers.Add(worker);
        return new JobAcceptedDto { JobId = id };
    }

    public bool Cancel(string id)
    {
        if (!_jobs.TryGetValue(id, out JobRecord? job)) return false;
        job.RequestCancel();
        return true;
    }

    private async Task RunJobAsync(JobRecord job)
    {
        bool slotAcquired = false;
        try
        {
            await _slots.WaitAsync(job.CancellationToken).ConfigureAwait(false);
            slotAcquired = true;
            Interlocked.Decrement(ref _queued);
            int active = Interlocked.Increment(ref _active);
            UpdatePeakActive(active);
            job.MarkStarted();
            JobProcessResult result = await _processor.ProcessAsync(job, job.CancellationToken).ConfigureAwait(false);
            job.MarkSucceeded(result);
            Interlocked.Increment(ref _succeeded);
            Interlocked.Add(ref _totalFramesDelivered, result.FramesDelivered);
            Interlocked.Add(ref _totalFramesOutput, result.FramesOutput);
            Interlocked.Add(ref _totalOutputBytes, result.OutputBytes);
        }
        catch (OperationCanceledException)
        {
            job.MarkCancelled();
            Interlocked.Increment(ref _cancelled);
        }
        catch (Exception ex)
        {
            job.MarkFailed(ex.Message);
            Interlocked.Increment(ref _failed);
        }
        finally
        {
            if (slotAcquired)
            {
                Interlocked.Decrement(ref _active);
                _slots.Release();
            }
            else
            {
                Interlocked.Decrement(ref _queued);
            }
            job.DisposeCts();
        }
    }

    private void UpdatePeakActive(int active)
    {
        int current;
        while (active > (current = Volatile.Read(ref _peakActive)))
        {
            if (Interlocked.CompareExchange(ref _peakActive, active, current) == current) break;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        foreach (JobRecord job in _jobs.Values) job.RequestCancel();
        Task[] workers = _workers.ToArray();
        if (workers.Length > 0)
            await Task.WhenAny(Task.WhenAll(workers), Task.Delay(TimeSpan.FromSeconds(10))).ConfigureAwait(false);
        _shutdown.Dispose();
    }
}
