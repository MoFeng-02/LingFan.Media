using System.Text.Json;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Samples.ServerSimulation.Contracts;
using LingFan.Media.Samples.Video;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Hosts the simulated media server (Kestrel, loopback by default) with job and media endpoints.</summary>
internal sealed class SimulationServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly JobManager _jobs;
    private readonly ServiceProvider _provider;

    private SimulationServer(WebApplication app, JobManager jobs, ServiceProvider provider, string url)
    {
        _app = app;
        _jobs = jobs;
        _provider = provider;
        Url = url;
    }

    /// <summary>Base address the server is listening on.</summary>
    public string Url { get; }

    /// <summary>Job manager backing the endpoints.</summary>
    public JobManager Jobs => _jobs;

    public static async Task<SimulationServer> StartAsync(ServerOptions options)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(options.ListenUrl);
        WebApplication app = builder.Build();

        var services = new ServiceCollection();
        services.AddLingFanMedia()
            .AddFFmpeg(o =>
            {
                o.FFmpegLibraryPath = options.FFmpegLibraryDirectory;
                o.LogLevel = 16;
            })
            .AddHeadlessRenderer()
            .AddSilentAudioOutput();
        ServiceProvider provider = services.BuildServiceProvider();
        IMediaPlayerFactory playerFactory = provider.GetRequiredService<IMediaPlayerFactory>();
        IVideoWriterFactory? writerFactory = VideoWriterCatalog.Find(VideoWriterCatalog.CreateDefault(options.FFmpegLibraryDirectory), options.EncoderId);
        if (writerFactory is null || !writerFactory.IsAvailable)
            throw new InvalidOperationException($"Video encoder '{options.EncoderId}' is not available.");

        var jobs = new JobManager(options, new JobProcessor(options, writerFactory, playerFactory));
        MapEndpoints(app, jobs);

        await app.StartAsync().ConfigureAwait(false);
        string url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses.FirstOrDefault() ?? options.ListenUrl;
        return new SimulationServer(app, jobs, provider, url);
    }

    private static void MapEndpoints(WebApplication app, JobManager jobs)
    {
        app.MapGet("/health", () => Results.Json(jobs.GetHealth(), ServerJson.Options));
        app.MapGet("/metrics", () => Results.Json(jobs.GetMetrics(), ServerJson.Options));

        app.MapGet("/media/{name}", (string name) =>
        {
            string? path = jobs.ResolveMediaPath(name);
            if (path is null) return Results.NotFound();
            return Results.File(path, ContentTypeFor(name), enableRangeProcessing: true);
        });

        app.MapPost("/jobs", async (HttpContext context) =>
        {
            JobRequestDto? request;
            try
            {
                request = await JsonSerializer.DeserializeAsync<JobRequestDto>(context.Request.Body, ServerJson.Options, context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.Json(new { error = "invalid JSON body" }, ServerJson.Options, statusCode: 400);
            }
            JobAcceptedDto? accepted = jobs.Submit(request, out string? error);
            if (accepted is null) return Results.Json(new { error }, ServerJson.Options, statusCode: 400);
            return Results.Json(accepted, ServerJson.Options, statusCode: 202);
        });

        app.MapGet("/jobs/{id}", (string id) =>
        {
            JobStatusDto? status = jobs.Get(id);
            return status is null ? Results.NotFound() : Results.Json(status, ServerJson.Options);
        });

        app.MapGet("/jobs/{id}/result", (string id) =>
        {
            JobStatusDto? status = jobs.Get(id);
            if (status is null) return Results.NotFound();
            if (status.State != "succeeded")
                return Results.Json(new { error = "job has not succeeded", state = status.State }, ServerJson.Options, statusCode: 409);
            string? path = jobs.GetOutputPath(id);
            return path is null ? Results.NotFound() : Results.File(path, "video/mp4", enableRangeProcessing: true);
        });

        app.MapDelete("/jobs/{id}", (string id) =>
        {
            if (!jobs.Cancel(id)) return Results.NotFound();
            JobStatusDto? status = jobs.Get(id);
            return status is null ? Results.NotFound() : Results.Json(status, ServerJson.Options);
        });
    }

    private static string ContentTypeFor(string name)
    {
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mkv" => "video/x-matroska",
            ".ts" => "video/mp2t",
            _ => "application/octet-stream",
        };
    }

    public async ValueTask DisposeAsync()
    {
        try { await _app.StopAsync().ConfigureAwait(false); } catch (OperationCanceledException) { }
        await _jobs.DisposeAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        await _provider.DisposeAsync().ConfigureAwait(false);
    }
}
