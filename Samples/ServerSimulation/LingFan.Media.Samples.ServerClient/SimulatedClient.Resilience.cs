using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using LingFan.Media.Samples.ServerSimulation.Contracts;

namespace LingFan.Media.Samples.ServerClient;

public sealed partial class SimulatedClient
{
    private async Task<ScenarioResult> RunCancelAsync(CancellationToken ct)
    {
        var checks = new List<ScenarioCheck>();
        var jobs = new List<ScenarioJobSummary>();
        string jobId = await SubmitAsync(NewRequest(), ct);

        JobStatusDto? running = null;
        var waitClock = Stopwatch.StartNew();
        while (waitClock.Elapsed < TimeSpan.FromSeconds(30))
        {
            JobStatusDto? snapshot = await GetJobAsync(jobId, ct);
            if (snapshot is not null && snapshot.State == "running") { running = snapshot; break; }
            if (snapshot is not null && snapshot.State is "succeeded" or "failed" or "cancelled") break;
            await Task.Delay(50, ct);
        }
        checks.Add(new ScenarioCheck("job-reached-running", running is not null, $"state={running?.State ?? "not-running"}"));

        long cancelStart = Stopwatch.GetTimestamp();
        using HttpResponseMessage deleteResponse = await _http.DeleteAsync($"/jobs/{Uri.EscapeDataString(jobId)}", ct);
        checks.Add(new ScenarioCheck("delete-accepted", deleteResponse.IsSuccessStatusCode, $"status={(int)deleteResponse.StatusCode}"));
        JobStatusDto cancelled = await WaitTerminalAsync(jobId, TimeSpan.FromSeconds(30), ct);
        double cancelLatencyMs = (Stopwatch.GetTimestamp() - cancelStart) * 1000.0 / Stopwatch.Frequency;
        checks.Add(new ScenarioCheck("job-cancelled", cancelled.State == "cancelled", $"state={cancelled.State} error={cancelled.Error}"));
        checks.Add(new ScenarioCheck("cancel-latency-bounded", cancelLatencyMs < 15000, $"cancelLatencyMs={cancelLatencyMs:F0}"));
        jobs.Add(ToSummary(cancelled));

        bool drained = false;
        var drainClock = Stopwatch.StartNew();
        while (drainClock.Elapsed < TimeSpan.FromSeconds(15))
        {
            ServerMetricsDto? snapshot = await GetMetricsAsync(ct);
            if (snapshot is not null && snapshot.ActiveJobs == 0 && snapshot.QueuedJobs == 0) { drained = true; break; }
            await Task.Delay(100, ct);
        }
        checks.Add(new ScenarioCheck("server-recovered-after-cancel", drained, $"activeAndQueuedDrained={drained}"));

        string secondId = await SubmitAsync(NewRequest(), ct);
        JobStatusDto second = await WaitTerminalAsync(secondId, TimeSpan.FromMinutes(3), ct);
        checks.Add(new ScenarioCheck("job-after-cancel", second.State == "succeeded" && FramesComplete(second), $"state={second.State} delivered={second.FramesDelivered} output={second.FramesOutput}"));
        var secondSummary = ToSummary(second);
        string? downloaded = null;
        if (second.State == "succeeded" && _options.OutputDirectory is not null)
        {
            downloaded = await DownloadResultAsync(secondId, ct);
            AttachDownloadedResult(secondSummary, downloaded);
        }
        jobs.Add(secondSummary);
        return new ScenarioResult
        {
            Scenario = ScenarioNames.Cancel,
            Checks = checks,
            Jobs = jobs,
            RepresentativeJobId = second.State == "succeeded" ? secondId : null,
            RepresentativeResultPath = downloaded,
            Extra = new JsonObject { ["cancelLatencyMs"] = cancelLatencyMs, ["cancelledJobId"] = jobId },
        };
    }

    private async Task<ScenarioResult> RunDisconnectAsync(CancellationToken ct)
    {
        var checks = new List<ScenarioCheck>();
        var jobs = new List<ScenarioJobSummary>();
        string jobId;
        using (HttpClient abandoning = CreateClient(TimeSpan.FromMinutes(5)))
        {
            jobId = await SubmitAsync(NewRequest(), ct, abandoning);
            // Disposing the client closes its connection while the job keeps running server-side.
        }
        JobStatusDto status = await WaitTerminalAsync(jobId, TimeSpan.FromMinutes(3), ct);
        checks.Add(new ScenarioCheck("job-survives-client-disconnect", status.State == "succeeded" && FramesComplete(status), $"state={status.State} delivered={status.FramesDelivered} output={status.FramesOutput}"));

        using (HttpClient aborting = CreateClient(TimeSpan.FromMinutes(5)))
        {
            using HttpResponseMessage response = await aborting.GetAsync($"/media/{Uri.EscapeDataString(_options.MediaName)}", HttpCompletionOption.ResponseHeadersRead, ct);
            await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[32768];
            _ = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
        }

        using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, $"/media/{Uri.EscapeDataString(_options.MediaName)}");
        rangeRequest.Headers.Range = new RangeHeaderValue(0, 1023);
        using HttpResponseMessage rangeResponse = await _http.SendAsync(rangeRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        byte[] rangeBytes = await rangeResponse.Content.ReadAsByteArrayAsync(ct);
        checks.Add(new ScenarioCheck("media-range-after-abort", rangeResponse.StatusCode == HttpStatusCode.PartialContent && rangeBytes.Length == 1024 && rangeResponse.Content.Headers.ContentRange is not null, $"status={(int)rangeResponse.StatusCode} bytes={rangeBytes.Length} contentRange={rangeResponse.Content.Headers.ContentRange}"));

        HealthDto? health = await GetHealthAsync(ct);
        checks.Add(new ScenarioCheck("health-after-disconnect", health is not null && health.Status == "ok", $"active={health?.ActiveJobs}"));

        var summary = ToSummary(status);
        string? downloaded = null;
        if (status.State == "succeeded" && _options.OutputDirectory is not null)
        {
            downloaded = await DownloadResultAsync(jobId, ct);
            AttachDownloadedResult(summary, downloaded);
        }
        jobs.Add(summary);
        return new ScenarioResult
        {
            Scenario = ScenarioNames.Disconnect,
            Checks = checks,
            Jobs = jobs,
            RepresentativeJobId = status.State == "succeeded" ? jobId : null,
            RepresentativeResultPath = downloaded,
            PeakWorkingSetBytes = health?.WorkingSetBytes ?? 0,
            PeakManagedHeapBytes = health?.ManagedHeapBytes ?? 0,
        };
    }

    private async Task<ScenarioResult> RunSoakAsync(CancellationToken ct)
    {
        var checks = new List<ScenarioCheck>();
        var jobs = new List<ScenarioJobSummary>();
        var clock = Stopwatch.StartNew();
        long peakWorkingSet = 0;
        long peakManagedHeap = 0;
        int batches = 0;
        while (clock.Elapsed.TotalSeconds < _options.SoakSeconds || batches == 0)
        {
            batches++;
            int count = Math.Max(1, _options.Concurrency);
            string[] ids = await Task.WhenAll(Enumerable.Range(0, count).Select(_ => SubmitAsync(NewRequest(), ct)));
            Task<JobStatusDto[]> all = Task.WhenAll(ids.Select(id => WaitTerminalAsync(id, TimeSpan.FromMinutes(5), ct)));
            while (await Task.WhenAny(all, Task.Delay(200, ct)) != all)
            {
                ServerMetricsDto? snapshot = await GetMetricsAsync(ct);
                if (snapshot is not null)
                {
                    if (snapshot.WorkingSetBytes > peakWorkingSet) peakWorkingSet = snapshot.WorkingSetBytes;
                    if (snapshot.ManagedHeapBytes > peakManagedHeap) peakManagedHeap = snapshot.ManagedHeapBytes;
                }
            }
            JobStatusDto[] statuses = await all;
            foreach (JobStatusDto status in statuses) jobs.Add(ToSummary(status));
            if (statuses.Any(status => status.State != "succeeded")) break;
        }

        bool allSucceeded = jobs.Count > 0 && jobs.All(job => job.State == "succeeded");
        checks.Add(new ScenarioCheck("soak-jobs-succeeded", allSucceeded, $"jobs={jobs.Count} states={string.Join(",", jobs.Select(job => job.State).Distinct())}"));
        checks.Add(new ScenarioCheck("soak-multiple-jobs", jobs.Count >= 2, $"jobs={jobs.Count} soakSeconds={_options.SoakSeconds}"));
        const long maxManagedHeapBytes = 512L * 1024 * 1024;
        const long maxWorkingSetBytes = 1536L * 1024 * 1024;
        checks.Add(new ScenarioCheck("soak-memory-bounded", peakManagedHeap > 0 && peakManagedHeap < maxManagedHeapBytes && peakWorkingSet > 0 && peakWorkingSet < maxWorkingSetBytes, $"peakManagedHeap={peakManagedHeap} peakWorkingSet={peakWorkingSet} limits={maxManagedHeapBytes}/{maxWorkingSetBytes}"));

        string? representativeId = jobs.FirstOrDefault(job => job.State == "succeeded")?.JobId;
        string? downloaded = null;
        if (representativeId is not null && _options.OutputDirectory is not null)
        {
            downloaded = await DownloadResultAsync(representativeId, ct);
            AttachDownloadedResult(jobs.First(job => job.JobId == representativeId), downloaded);
        }
        return new ScenarioResult
        {
            Scenario = ScenarioNames.Soak,
            Checks = checks,
            Jobs = jobs,
            RepresentativeJobId = representativeId,
            RepresentativeResultPath = downloaded,
            PeakWorkingSetBytes = peakWorkingSet,
            PeakManagedHeapBytes = peakManagedHeap,
            Extra = new JsonObject { ["peakWorkingSetBytes"] = peakWorkingSet, ["peakManagedHeapBytes"] = peakManagedHeap, ["batches"] = batches, ["soakSeconds"] = _options.SoakSeconds },
        };
    }

    private async Task<ScenarioResult> RunBadInputAsync(CancellationToken ct)
    {
        var checks = new List<ScenarioCheck>();
        var statuses = new JsonObject();
        var failures = new List<string>();

        async Task ExpectAsync(string name, HttpStatusCode expected, HttpMethod method, string path, HttpContent? content = null)
        {
            (HttpStatusCode status, string _) = await SendAsync(method, path, content, ct);
            statuses[name] = (int)status;
            if (status != expected) failures.Add($"{name}: got {(int)status}, expected {(int)expected}");
        }

        await ExpectAsync("unknown-media", HttpStatusCode.BadRequest, HttpMethod.Post, "/jobs", JsonContent.Create(new JobRequestDto { Input = "no-such-media.mp4" }, options: ServerJson.Options));
        await ExpectAsync("missing-input", HttpStatusCode.BadRequest, HttpMethod.Post, "/jobs", JsonContent.Create(new JobRequestDto { Input = null }, options: ServerJson.Options));
        await ExpectAsync("unknown-effect", HttpStatusCode.BadRequest, HttpMethod.Post, "/jobs", JsonContent.Create(new JobRequestDto { Input = _options.MediaName, Effect = "no-such-effect" }, options: ServerJson.Options));
        await ExpectAsync("malformed-json", HttpStatusCode.BadRequest, HttpMethod.Post, "/jobs", new StringContent("{not json", Encoding.UTF8, "application/json"));
        await ExpectAsync("unknown-job", HttpStatusCode.NotFound, HttpMethod.Get, "/jobs/does-not-exist");
        await ExpectAsync("unknown-job-cancel", HttpStatusCode.NotFound, HttpMethod.Delete, "/jobs/does-not-exist");
        await ExpectAsync("unknown-job-result", HttpStatusCode.NotFound, HttpMethod.Get, "/jobs/does-not-exist/result");
        await ExpectAsync("missing-media", HttpStatusCode.NotFound, HttpMethod.Get, "/media/no-such-media.mp4");

        (HttpStatusCode traversalStatus, string _) = await SendAsync(HttpMethod.Get, "/media/..%2F..%2Fetc%2Fpasswd", null, ct);
        statuses["traversal"] = (int)traversalStatus;
        if (traversalStatus == HttpStatusCode.OK) failures.Add("traversal: request was accepted");

        checks.Add(new ScenarioCheck("bad-input-rejected", failures.Count == 0, failures.Count == 0 ? "all invalid requests were rejected with expected status codes" : string.Join("; ", failures)));
        HealthDto? health = await GetHealthAsync(ct);
        checks.Add(new ScenarioCheck("health-after-bad-input", health is not null && health.Status == "ok" && health.ActiveJobs == 0 && health.QueuedJobs == 0, $"status={health?.Status} active={health?.ActiveJobs} queued={health?.QueuedJobs}"));
        return new ScenarioResult
        {
            Scenario = ScenarioNames.BadInput,
            Checks = checks,
            Extra = new JsonObject { ["statuses"] = statuses },
            PeakWorkingSetBytes = health?.WorkingSetBytes ?? 0,
            PeakManagedHeapBytes = health?.ManagedHeapBytes ?? 0,
        };
    }
}
