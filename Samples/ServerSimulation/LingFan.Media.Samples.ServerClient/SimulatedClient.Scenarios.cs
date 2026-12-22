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
    private async Task<ScenarioResult> RunSmokeAsync(CancellationToken ct)
    {
        var checks = new List<ScenarioCheck>();
        HealthDto? health = await GetHealthAsync(ct);
        checks.Add(new ScenarioCheck("health-ok", health is not null && health.Status == "ok", $"status={health?.Status}"));
        ServerMetricsDto? metrics = await GetMetricsAsync(ct);
        checks.Add(new ScenarioCheck("metrics-ok", metrics is not null, $"submitted={metrics?.TotalSubmitted}"));

        string jobId = await SubmitAsync(NewRequest(), ct);
        JobStatusDto status = await WaitTerminalAsync(jobId, TimeSpan.FromMinutes(3), ct);
        checks.Add(new ScenarioCheck("job-succeeded", status.State == "succeeded", $"state={status.State} error={status.Error}"));
        checks.Add(new ScenarioCheck("job-frames-complete", FramesComplete(status), $"delivered={status.FramesDelivered} output={status.FramesOutput}"));
        checks.Add(new ScenarioCheck("job-no-drops", status.FramesDropped == 0, $"dropped={status.FramesDropped}"));

        string? downloaded = null;
        if (status.State == "succeeded" && _options.OutputDirectory is not null)
        {
            downloaded = await DownloadResultAsync(jobId, ct);
            long length = new FileInfo(downloaded).Length;
            checks.Add(new ScenarioCheck("result-downloaded", length > 0 && length == status.OutputBytes, $"bytes={length} reported={status.OutputBytes}"));
        }

        var summary = ToSummary(status);
        AttachDownloadedResult(summary, downloaded);
        return new ScenarioResult
        {
            Scenario = ScenarioNames.Smoke,
            Checks = checks,
            Jobs = { summary },
            RepresentativeJobId = status.State == "succeeded" ? jobId : null,
            RepresentativeResultPath = downloaded,
            PeakWorkingSetBytes = health?.WorkingSetBytes ?? 0,
            PeakManagedHeapBytes = health?.ManagedHeapBytes ?? 0,
        };
    }

    private async Task<ScenarioResult> RunConcurrencyAsync(CancellationToken ct)
    {
        int count = Math.Max(2, _options.Concurrency);
        var checks = new List<ScenarioCheck>();
        var jobs = new List<ScenarioJobSummary>();
        int peakObserved = 0;
        using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task pollTask = Task.Run(async () =>
        {
            while (!pollCts.IsCancellationRequested)
            {
                try
                {
                    ServerMetricsDto? snapshot = await GetMetricsAsync(pollCts.Token);
                    if (snapshot is not null && snapshot.ActiveJobs > peakObserved) peakObserved = snapshot.ActiveJobs;
                }
                catch (OperationCanceledException) { break; }
                catch (HttpRequestException) { }
                try { await Task.Delay(100, pollCts.Token); }
                catch (OperationCanceledException) { break; }
            }
        }, pollCts.Token);

        try
        {
            Task<string>[] submits = Enumerable.Range(0, count).Select(_ => SubmitAsync(NewRequest(), ct)).ToArray();
            string[] ids = await Task.WhenAll(submits);
            JobStatusDto[] statuses = await Task.WhenAll(ids.Select(id => WaitTerminalAsync(id, TimeSpan.FromMinutes(5), ct)));
            foreach (JobStatusDto status in statuses) jobs.Add(ToSummary(status));

            checks.Add(new ScenarioCheck("all-succeeded", statuses.All(s => s.State == "succeeded"), string.Join(",", statuses.Select(s => s.State))));
            checks.Add(new ScenarioCheck("frames-complete", statuses.All(FramesComplete), string.Join(",", statuses.Select(s => $"{s.FramesDelivered}/{s.FramesOutput}"))));
            checks.Add(new ScenarioCheck("no-drops", statuses.All(s => s.FramesDropped == 0), string.Join(",", statuses.Select(s => s.FramesDropped))));
            checks.Add(new ScenarioCheck("concurrency-observed", peakObserved >= count, $"peakObservedActive={peakObserved} requested={count}"));

            string? representativeId = statuses.FirstOrDefault(s => s.State == "succeeded")?.JobId;
            string? downloaded = null;
            if (representativeId is not null && _options.OutputDirectory is not null)
            {
                downloaded = await DownloadResultAsync(representativeId, ct);
                AttachDownloadedResult(jobs.First(job => job.JobId == representativeId), downloaded);
            }
            return new ScenarioResult
            {
                Scenario = ScenarioNames.Concurrency,
                Checks = checks,
                Jobs = jobs,
                RepresentativeJobId = representativeId,
                RepresentativeResultPath = downloaded,
            };
        }
        finally
        {
            pollCts.Cancel();
            try { await pollTask; } catch (OperationCanceledException) { }
        }
    }

    private async Task<ScenarioResult> RunSlowClientAsync(CancellationToken ct)
    {
        var checks = new List<ScenarioCheck>();
        var jobs = new List<ScenarioJobSummary>();
        using HttpClient slowHttp = CreateClient(TimeSpan.FromMinutes(5));
        using HttpResponseMessage mediaResponse = await slowHttp.GetAsync($"/media/{Uri.EscapeDataString(_options.MediaName)}", HttpCompletionOption.ResponseHeadersRead, ct);
        checks.Add(new ScenarioCheck("slow-media-headers", mediaResponse.StatusCode == HttpStatusCode.OK && mediaResponse.Content.Headers.ContentLength > 0, $"status={(int)mediaResponse.StatusCode} length={mediaResponse.Content.Headers.ContentLength}"));

        string jobId;
        JobStatusDto status;
        await using (Stream mediaStream = await mediaResponse.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[65536];
            _ = await mediaStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            // The slow consumer keeps its media response open; the server must still complete a job meanwhile.
            jobId = await SubmitAsync(NewRequest(), ct);
            status = await WaitTerminalAsync(jobId, TimeSpan.FromMinutes(3), ct);
            checks.Add(new ScenarioCheck("job-during-slow-client", status.State == "succeeded" && FramesComplete(status), $"state={status.State} delivered={status.FramesDelivered} output={status.FramesOutput}"));
            await Task.Delay(500, ct);
            _ = await mediaStream.ReadAsync(buffer.AsMemory(0, 4096), ct);
        }

        bool resultAborted = false;
        if (status.State == "succeeded")
        {
            using HttpClient slowResultHttp = CreateClient(TimeSpan.FromMinutes(5));
            using HttpResponseMessage resultResponse = await slowResultHttp.GetAsync($"/jobs/{jobId}/result", HttpCompletionOption.ResponseHeadersRead, ct);
            if (resultResponse.StatusCode == HttpStatusCode.OK)
            {
                await using Stream resultStream = await resultResponse.Content.ReadAsStreamAsync(ct);
                var prefix = new byte[32768];
                int read = await resultStream.ReadAsync(prefix.AsMemory(0, prefix.Length), ct);
                await Task.Delay(300, ct);
                resultAborted = read > 0;
            }
        }
        checks.Add(new ScenarioCheck("slow-result-aborted", resultAborted, "opened result stream, read a prefix and closed early"));

        HealthDto? health = await GetHealthAsync(ct);
        checks.Add(new ScenarioCheck("health-after-slow-client", health is not null && health.Status == "ok", $"active={health?.ActiveJobs} queued={health?.QueuedJobs}"));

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
            Scenario = ScenarioNames.SlowClient,
            Checks = checks,
            Jobs = jobs,
            RepresentativeJobId = status.State == "succeeded" ? jobId : null,
            RepresentativeResultPath = downloaded,
            PeakWorkingSetBytes = health?.WorkingSetBytes ?? 0,
            PeakManagedHeapBytes = health?.ManagedHeapBytes ?? 0,
        };
    }
}
