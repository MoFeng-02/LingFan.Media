using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.ServerClient;
using LingFan.Media.Samples.ServerSimulation.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Runs simulated client scenarios against an in-process server and writes one run bundle per scenario.</summary>
internal sealed class SimulationRunner
{
    private const string SampleId = "server.simulation";
    private readonly SimulationOptions _options;
    private readonly string _ffmpegDir;
    private readonly string _mediaDirectory;
    private readonly string _inputPath;
    private readonly string _mediaName;
    private readonly string _configuration;
    private readonly string? _repoRoot;

    public SimulationRunner(SimulationOptions options, string ffmpegDir, string mediaDirectory, string inputPath, string mediaName, string configuration, string? repoRoot)
    {
        _options = options;
        _ffmpegDir = ffmpegDir;
        _mediaDirectory = mediaDirectory;
        _inputPath = inputPath;
        _mediaName = mediaName;
        _configuration = configuration;
        _repoRoot = repoRoot;
    }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        string artifactsRoot = WorkspacePaths.ResolveArtifactsRoot(_options.ArtifactsRoot);
        string jobsDirectory = Path.Combine(artifactsRoot, "server.simulation", "work");
        Directory.CreateDirectory(jobsDirectory);
        var serverOptions = new ServerOptions
        {
            MediaDirectory = _mediaDirectory,
            JobsDirectory = jobsDirectory,
            FFmpegLibraryDirectory = _ffmpegDir,
            MaxConcurrency = Math.Max(2, _options.Concurrency),
            ListenUrl = "http://127.0.0.1:0",
        };
        await using SimulationServer server = await SimulationServer.StartAsync(serverOptions);

        var services = new ServiceCollection();
        services.AddLingFanMedia()
            .AddFFmpeg(o => { o.FFmpegLibraryPath = _ffmpegDir; o.LogLevel = 16; })
            .AddHeadlessRenderer()
            .AddSilentAudioOutput();
        await using ServiceProvider provider = services.BuildServiceProvider();
        IMediaPlayerFactory playerFactory = provider.GetRequiredService<IMediaPlayerFactory>();

        string[] scenarios = _options.Scenario == "all"
            ? ScenarioNames.All
            : _options.Scenario.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int exitCode = 0;

        foreach (string scenario in scenarios)
        {
            var bundle = new RunBundle(SampleId, _configuration, artifactsRoot);
            ScenarioResult result;
            try
            {
                var client = new SimulatedClient(new ClientScenarioOptions
                {
                    BaseAddress = server.Url,
                    MediaName = _mediaName,
                    Concurrency = _options.Concurrency,
                    SoakSeconds = _options.SoakSeconds,
                    OutputDirectory = bundle.OutputDirectory,
                });
                result = await client.RunAsync(scenario, ct);
            }
            catch (Exception ex)
            {
                exitCode = 2;
                await WriteErrorBundleAsync(bundle, scenario, ex);
                Console.WriteLine($"Bundle : {bundle.RunDirectory}");
                Console.WriteLine($"Status : error (exit 2) scenario={scenario} error={ex.Message}");
                continue;
            }

            var checks = result.Checks.Select(check => new CheckResult { Id = check.Id, Passed = check.Passed, Detail = check.Detail }).ToList();
            var tiles = new List<ContactTile>();
            var outputs = new List<string>();
            if (result.RepresentativeResultPath is not null && File.Exists(result.RepresentativeResultPath))
            {
                long decoded = await ResultFrameSampler.SampleAsync(playerFactory, result.RepresentativeResultPath, bundle, _options.SampleFrames, tiles, "result");
                outputs.Add("output/" + Path.GetFileName(result.RepresentativeResultPath));
                ScenarioJobSummary? representative = result.Jobs.FirstOrDefault(job => job.JobId == result.RepresentativeJobId);
                checks.Add(new CheckResult { Id = "result-decoded", Passed = representative is not null && decoded == representative.FramesOutput && decoded > 0, Detail = $"decoded={decoded} expected={representative?.FramesOutput}" });
            }
            if (tiles.Count > 0) ContactSheet.Build(tiles, bundle.ContactSheetPath);
            else if (_options.SampleFrames > 0) bundle.AddLog("warning", "contact-sheet", "no representative result video was available for sampling");

            var manifest = CreateManifest(bundle, scenario, outputs);
            manifest.FinishedAtUtc = DateTimeOffset.UtcNow;
            var metrics = BuildMetrics(bundle, scenario, result, checks);
            bool passed = checks.All(check => check.Passed);
            metrics.Status = passed ? MetricsSchema.StatusPassed : MetricsSchema.StatusFailed;
            metrics.ExitCode = passed ? 0 : 1;
            bundle.Finish(manifest, metrics);

            Console.WriteLine($"Bundle : {bundle.RunDirectory}");
            Console.WriteLine($"Status : {metrics.Status} (exit {metrics.ExitCode}) scenario={scenario} wall={result.WallMs:F0}ms jobs={result.Jobs.Count}");
            if (!passed)
            {
                if (exitCode == 0) exitCode = 1;
                foreach (CheckResult check in checks.Where(c => !c.Passed))
                    Console.WriteLine($"  [FAIL] {check.Id}: {check.Detail}");
            }
        }
        return exitCode;
    }

    private async Task WriteErrorBundleAsync(RunBundle bundle, string scenario, Exception ex)
    {
        bundle.AddLog("error", "server.simulation", ex.ToString());
        var manifest = CreateManifest(bundle, scenario, new List<string>());
        manifest.FinishedAtUtc = DateTimeOffset.UtcNow;
        var metrics = new MetricsDocument
        {
            RunId = bundle.RunId,
            SampleId = SampleId,
            Configuration = _configuration,
            Status = MetricsSchema.StatusError,
            ExitCode = 2,
            Error = ex.Message,
            Measurement = new MeasurementInfo { WarmupRuns = 0, MeasuredRuns = 1 },
            Checks = new List<CheckResult> { new() { Id = "run-completed", Passed = false, Detail = ex.Message } },
        };
        bundle.Finish(manifest, metrics);
        await Task.CompletedTask;
    }

    private ManifestDocument CreateManifest(RunBundle bundle, string scenario, List<string> outputs)
    {
        return new ManifestDocument
        {
            RunId = bundle.RunId,
            StartedAtUtc = bundle.StartedAtUtc,
            Sample = new SampleInfo { Id = SampleId, Name = "Simulated Media Server", Version = "0.1.0" },
            Build = EnvironmentCollector.CollectBuild(_configuration),
            Runtime = EnvironmentCollector.CollectRuntime(),
            Input = new InputInfo { Path = RelativeInputPath(), Sha256 = ComputeSha256(_inputPath) },
            Config = new JsonObject
            {
                ["scenario"] = scenario,
                ["media"] = _mediaName,
                ["effect"] = "color-grade",
                ["brightness"] = 0.08,
                ["contrast"] = 1.15,
                ["saturation"] = 0.85,
                ["concurrency"] = _options.Concurrency,
                ["soakSeconds"] = _options.SoakSeconds,
                ["sampleFrames"] = _options.SampleFrames,
                ["mode"] = "Fastest",
                ["backend"] = "ffmpeg",
                ["encoder"] = "ffmpeg-cli",
                ["server"] = "in-process Kestrel loopback",
            },
            Artifacts = new ArtifactsInfo { Outputs = outputs },
        };
    }

    private static MetricsDocument BuildMetrics(RunBundle bundle, string scenario, ScenarioResult result, List<CheckResult> checks)
    {
        var jobs = result.Jobs;
        long framesDelivered = jobs.Sum(job => job.FramesDelivered);
        long framesOutput = jobs.Sum(job => job.FramesOutput);
        long framesDropped = jobs.Sum(job => job.FramesDropped);
        double wallMs = result.WallMs;
        double throughput = wallMs > 0 ? framesDelivered / (wallMs / 1000.0) : 0;

        var stages = new Dictionary<string, StageStats>();
        List<double> jobWalls = jobs.Where(job => job.WallMs.HasValue).Select(job => job.WallMs!.Value).ToList();
        List<double> queueWaits = jobs.Where(job => job.QueueWaitMs.HasValue).Select(job => job.QueueWaitMs!.Value).ToList();
        if (jobWalls.Count > 0) stages["jobWall"] = MetricsMath.ToStageStats(jobWalls);
        if (queueWaits.Count > 0) stages["queueWait"] = MetricsMath.ToStageStats(queueWaits);

        var run = new RunMetrics
        {
            Index = 0,
            WallMs = wallMs,
            ThroughputFps = throughput,
            FramesDecoded = null,
            FramesDelivered = framesDelivered,
            FramesDropped = framesDropped,
            FramesOutput = framesOutput,
            PeakWorkingSetBytes = result.PeakWorkingSetBytes,
            PeakManagedHeapBytes = result.PeakManagedHeapBytes,
            StagesMs = stages,
        };
        var aggregate = new AggregateInfo
        {
            WallMs = MetricsMath.ToRange(new[] { wallMs }),
            ThroughputFps = MetricsMath.ToRange(new[] { throughput }),
            FramesDecoded = null,
            FramesDelivered = framesDelivered,
            FramesDropped = framesDropped,
            FramesOutput = framesOutput,
            PeakWorkingSetBytes = result.PeakWorkingSetBytes,
            PeakManagedHeapBytes = result.PeakManagedHeapBytes,
            StagesMs = stages.ToDictionary(pair => pair.Key, pair => new AggregateStage { P50 = pair.Value.P50, P95 = pair.Value.P95, P99 = pair.Value.P99 }),
        };

        var jobArray = new JsonArray();
        foreach (ScenarioJobSummary job in jobs)
        {
            jobArray.Add(new JsonObject
            {
                ["jobId"] = job.JobId,
                ["state"] = job.State,
                ["wallMs"] = job.WallMs,
                ["queueWaitMs"] = job.QueueWaitMs,
                ["framesDelivered"] = job.FramesDelivered,
                ["framesOutput"] = job.FramesOutput,
                ["framesDropped"] = job.FramesDropped,
                ["outputBytes"] = job.OutputBytes,
                ["error"] = job.Error,
                ["downloadedResult"] = job.DownloadedResult,
            });
        }
        var custom = new JsonObject
        {
            ["scenario"] = scenario,
            ["jobs"] = jobArray,
            ["extra"] = result.Extra,
        };

        return new MetricsDocument
        {
            RunId = bundle.RunId,
            SampleId = SampleId,
            Configuration = bundle.Configuration,
            Measurement = new MeasurementInfo { WarmupRuns = 0, MeasuredRuns = 1 },
            Runs = new List<RunMetrics> { run },
            Aggregate = aggregate,
            Checks = checks,
            Custom = custom,
        };
    }

    private string RelativeInputPath()
    {
        if (_repoRoot is not null)
        {
            string root = _repoRoot.EndsWith(Path.DirectorySeparatorChar) ? _repoRoot : _repoRoot + Path.DirectorySeparatorChar;
            if (_inputPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(_repoRoot, _inputPath).Replace('\\', '/');
        }
        return _mediaName;
    }

    private static string ComputeSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
