using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using LingFan.Media.Samples.ServerSimulation.Contracts;

namespace LingFan.Media.Samples.ServerClient;

/// <summary>Drives the simulated server over real HTTP: submits jobs, polls state, downloads results and aborts streams.</summary>
public sealed partial class SimulatedClient
{
    private readonly ClientScenarioOptions _options;
    private readonly HttpClient _http;
    private readonly Uri _baseAddress;

    public SimulatedClient(ClientScenarioOptions options)
    {
        _options = options;
        _baseAddress = new Uri(options.BaseAddress, UriKind.Absolute);
        _http = CreateClient(TimeSpan.FromMinutes(10));
    }

    public async Task<ScenarioResult> RunAsync(string scenario, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        ScenarioResult result = scenario switch
        {
            ScenarioNames.Smoke => await RunSmokeAsync(ct),
            ScenarioNames.Concurrency => await RunConcurrencyAsync(ct),
            ScenarioNames.SlowClient => await RunSlowClientAsync(ct),
            ScenarioNames.Cancel => await RunCancelAsync(ct),
            ScenarioNames.Disconnect => await RunDisconnectAsync(ct),
            ScenarioNames.Soak => await RunSoakAsync(ct),
            ScenarioNames.BadInput => await RunBadInputAsync(ct),
            _ => throw new ArgumentException($"Unknown scenario: {scenario}"),
        };
        return result with { WallMs = clock.Elapsed.TotalMilliseconds };
    }

    private HttpClient CreateClient(TimeSpan timeout) => new() { BaseAddress = _baseAddress, Timeout = timeout };

    private JobRequestDto NewRequest() => new()
    {
        Input = _options.MediaName,
        Effect = "color-grade",
        Brightness = _options.Brightness,
        Contrast = _options.Contrast,
        Saturation = _options.Saturation,
    };

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, HttpContent? content = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        using HttpResponseMessage response = await _http.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<string> SubmitAsync(JobRequestDto job, CancellationToken ct = default, HttpClient? http = null)
    {
        HttpClient client = http ?? _http;
        using HttpResponseMessage response = await client.PostAsJsonAsync("/jobs", job, ServerJson.Options, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw new InvalidOperationException($"POST /jobs returned {(int)response.StatusCode}: {body}");
        JobAcceptedDto? accepted = System.Text.Json.JsonSerializer.Deserialize<JobAcceptedDto>(body, ServerJson.Options);
        return accepted?.JobId ?? throw new InvalidOperationException("POST /jobs returned no jobId.");
    }

    private async Task<JobStatusDto?> GetJobAsync(string jobId, CancellationToken ct = default)
    {
        using HttpResponseMessage response = await _http.GetAsync($"/jobs/{Uri.EscapeDataString(jobId)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JobStatusDto>(ServerJson.Options, ct);
    }

    private async Task<JobStatusDto> WaitTerminalAsync(string jobId, TimeSpan timeout, CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            JobStatusDto? status = await GetJobAsync(jobId, ct);
            if (status is not null && status.State is "succeeded" or "failed" or "cancelled")
                return status;
            await Task.Delay(100, ct);
        }
        throw new TimeoutException($"Job {jobId} did not reach a terminal state within {timeout.TotalSeconds:F0}s.");
    }

    private async Task<HealthDto?> GetHealthAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<HealthDto>("/health", ServerJson.Options, ct);

    private async Task<ServerMetricsDto?> GetMetricsAsync(CancellationToken ct = default)
        => await _http.GetFromJsonAsync<ServerMetricsDto>("/metrics", ServerJson.Options, ct);

    private async Task<string> DownloadResultAsync(string jobId, CancellationToken ct = default)
    {
        string directory = _options.OutputDirectory ?? Path.Combine(Path.GetTempPath(), "lingfan-samples-server-client");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"result-{jobId}.mp4");
        using HttpResponseMessage response = await _http.GetAsync($"/jobs/{Uri.EscapeDataString(jobId)}/result", HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using FileStream file = File.Create(path);
        await response.Content.CopyToAsync(file, ct);
        return path;
    }

    private static ScenarioJobSummary ToSummary(JobStatusDto status) => new()
    {
        JobId = status.JobId,
        State = status.State,
        WallMs = status.WallMs,
        QueueWaitMs = status.QueueWaitMs,
        FramesDelivered = status.FramesDelivered,
        FramesOutput = status.FramesOutput,
        FramesDropped = status.FramesDropped,
        OutputBytes = status.OutputBytes,
        Error = status.Error,
    };

    private static bool FramesComplete(JobStatusDto status) => status.FramesDelivered > 0 && status.FramesOutput == status.FramesDelivered;

    private void AttachDownloadedResult(ScenarioJobSummary summary, string? path)
    {
        if (path is null) return;
        summary.DownloadedResult = Path.GetFileName(path);
        summary.DownloadedResultPath = path;
    }
}
