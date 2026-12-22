using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.Video;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Samples.Effects.Hard;

/// <summary>Runs motion-compensated frame interpolation over real video frames and writes a run bundle.</summary>
internal sealed class HardRunner
{
    private readonly HardOptions _options;
    private readonly string _ffmpegDir;
    private readonly string _inputPath;
    private readonly string _configuration;
    private readonly RunBundle _bundle;
    private readonly string? _repoRoot;
    private readonly string _inputSha256;
    private readonly List<ContactTile> _tiles = new();
    private readonly List<string> _outputs = new();
    private readonly List<string> _measuredDigests = new();
    private string? _captureDigest;
    private long? _captureFrames;

    public HardRunner(HardOptions options, string ffmpegDir, string inputPath, string configuration, RunBundle bundle, string? repoRoot)
    {
        _options = options;
        _ffmpegDir = ffmpegDir;
        _inputPath = inputPath;
        _configuration = configuration;
        _bundle = bundle;
        _repoRoot = repoRoot;
        _inputSha256 = ComputeSha256(inputPath);
    }

    public async Task<RunSummary> RunAsync()
    {
        var manifest = new ManifestDocument
        {
            RunId = _bundle.RunId,
            StartedAtUtc = _bundle.StartedAtUtc,
            Sample = new SampleInfo { Id = HardConstants.SampleId, Name = HardConstants.SampleName, Version = HardConstants.SampleVersion },
            Build = EnvironmentCollector.CollectBuild(_configuration),
            Runtime = EnvironmentCollector.CollectRuntime(),
        };
        manifest.Config = new JsonObject
        {
            ["mode"] = "Fastest",
            ["backend"] = "ffmpeg",
            ["encoder"] = _options.Encoder,
            ["container"] = _options.Container,
            ["videoCodec"] = _options.VideoCodec,
            ["audioMode"] = _options.AudioMode,
            ["bitrateKbps"] = _options.BitrateKbps,
            ["flowScale"] = _options.FlowScale,
            ["flowBlock"] = _options.FlowBlock,
            ["flowSearch"] = _options.FlowSearch,
            ["outputRateMultiplier"] = HardConstants.OutputRateMultiplier,
            ["warmupRuns"] = _options.Warmup,
            ["measuredRuns"] = _options.Runs,
            ["sampleFrames"] = _options.SampleFrames,
            ["sampledFrom"] = _options.SampleFrames > 0 ? "dedicated capture run" : "none",
        };

        var executor = new HardRunExecutor(_options, _bundle, _inputPath, _inputSha256, _repoRoot, _tiles);
        var checks = new List<CheckResult>();
        foreach (EffectInvariantResult invariant in InterpolationInvariants.Run())
            checks.Add(new CheckResult { Id = invariant.Id, Passed = invariant.Passed, Detail = invariant.Detail });

        var runs = new List<RunMetrics>();
        var results = new List<HardRunResult>();
        var pooled = new Dictionary<string, List<double>>
        {
            ["frameArrival"] = new(), ["convert"] = new(), ["estimate"] = new(), ["interpolate"] = new(),
            ["effect"] = new(), ["encodeWrite"] = new(), ["encode"] = new(),
        };
        string status = MetricsSchema.StatusPassed;
        string? error = null;
        int exitCode = 0;
        IVideoWriterFactory? videoFactory = null;

        try
        {
            IReadOnlyList<IVideoWriterFactory> factories = VideoWriterCatalog.CreateDefault(_ffmpegDir);
            videoFactory = VideoWriterCatalog.Find(factories, _options.Encoder)
                ?? throw new ArgumentException($"Unknown encoder '{_options.Encoder}'. Known: {string.Join(", ", factories.Select(f => f.EncoderId))}");
            if (!videoFactory.IsAvailable)
                throw new InvalidOperationException($"Encoder '{videoFactory.EncoderId}' is not available on this machine.");

            var services = new ServiceCollection();
            services.AddLingFanMedia()
                .AddFFmpeg(o => { o.FFmpegLibraryPath = _ffmpegDir; o.LogLevel = 16; })
                .AddHeadlessRenderer()
                .AddSilentAudioOutput();
            await using ServiceProvider provider = services.BuildServiceProvider();
            IMediaPlayerFactory playerFactory = provider.GetRequiredService<IMediaPlayerFactory>();

            for (int i = 0; i < _options.Warmup; i++)
                await executor.RunOnceAsync(playerFactory, videoFactory, capture: false, "result-warmup");

            if (_options.SampleFrames > 0)
            {
                (HardRunResult capture, string captureOutput) = await executor.RunOnceAsync(playerFactory, videoFactory, capture: true, "result-capture");
                _outputs.Add(captureOutput);
                _captureDigest = capture.OutputDigest;
                _captureFrames = capture.FramesDelivered;
            }

            InputInfo? inputInfo = null;
            string? firstMeasuredOutput = null;
            for (int i = 0; i < _options.Runs; i++)
            {
                (HardRunResult result, string relativeOutput) = await executor.RunOnceAsync(playerFactory, videoFactory, capture: false, $"result-{i}");
                _outputs.Add(relativeOutput);
                inputInfo ??= result.InputInfo;
                firstMeasuredOutput ??= Path.Combine(_bundle.RunDirectory, relativeOutput);
                _measuredDigests.Add(result.OutputDigest);
                results.Add(result);
                runs.Add(HardMetrics.ToRunMetrics(i, result));
                pooled["frameArrival"].AddRange(result.FrameArrivalMs);
                pooled["convert"].AddRange(result.ConvertMs);
                pooled["estimate"].AddRange(result.EstimateMs);
                pooled["interpolate"].AddRange(result.InterpolateMs);
                for (int f = 0; f < result.EstimateMs.Count; f++)
                    pooled["effect"].Add(result.EstimateMs[f] + result.InterpolateMs[f]);
                pooled["encodeWrite"].AddRange(result.EncodeWriteMs);
                pooled["encode"].Add(result.EncodeFinalizeMs);
            }
            manifest.Input = inputInfo ?? executor.BasicInputInfo();

            long decodedFrames = firstMeasuredOutput is null ? -1 : await executor.CountDecodedFramesAsync(playerFactory, firstMeasuredOutput);
            checks.AddRange(HardMetrics.EvaluateChecks(runs, results, _options.Runs, _captureFrames, _captureDigest, _measuredDigests, _outputs, _bundle.RunDirectory, decodedFrames));
            bool passed = checks.All(check => check.Passed);
            status = passed ? MetricsSchema.StatusPassed : MetricsSchema.StatusFailed;
            exitCode = passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            status = MetricsSchema.StatusError;
            exitCode = 2;
            error = ex.Message;
            _bundle.AddLog("error", "effects.hard", ex.ToString());
            checks.Add(new CheckResult { Id = "run-completed", Passed = false, Detail = ex.Message });
            manifest.Input = executor.BasicInputInfo();
        }

        if (_tiles.Count > 0) ContactSheet.Build(_tiles, _bundle.ContactSheetPath);
        else if (_options.SampleFrames > 0) _bundle.AddLog("warning", "contact-sheet", "no sampled frames were captured");

        manifest.FinishedAtUtc = DateTimeOffset.UtcNow;
        manifest.Artifacts.Outputs = _outputs.ToList();
        var custom = new JsonObject
        {
            ["encoder"] = _options.Encoder,
            ["capabilities"] = videoFactory is null ? null : CapabilitiesToJson(videoFactory.Capabilities),
            ["outputs"] = ToJsonArray(_outputs),
            ["measuredDigests"] = ToJsonArray(_measuredDigests),
            ["captureDigest"] = _captureDigest,
            ["interpolation"] = new JsonObject
            {
                ["method"] = "block-matching motion estimation + bidirectional motion-compensated midpoint",
                ["outputRateMultiplier"] = HardConstants.OutputRateMultiplier,
                ["flowScale"] = _options.FlowScale,
                ["flowBlock"] = _options.FlowBlock,
                ["flowSearch"] = _options.FlowSearch,
                ["maxDisplacementPx"] = _options.FlowSearch * _options.FlowScale,
                ["interpolatedFrames"] = results.Count == 0 ? 0 : results[0].InterpolatedFrames,
                ["outputFrameRate"] = results.Count == 0 ? 0 : results[0].OutputFrameRate,
            },
            ["outputThroughputFps"] = ToJsonArray(results.Select(r => HardConstants.FormatNumber(r.OutputThroughputFps))),
        };
        var metrics = new MetricsDocument
        {
            RunId = _bundle.RunId,
            SampleId = HardConstants.SampleId,
            Configuration = _configuration,
            Status = status,
            ExitCode = exitCode,
            Error = error,
            Measurement = new MeasurementInfo { WarmupRuns = _options.Warmup, MeasuredRuns = _options.Runs },
            Runs = runs,
            Aggregate = HardMetrics.Aggregate(runs, pooled),
            Checks = checks,
            Custom = custom,
        };
        _bundle.Finish(manifest, metrics);
        return new RunSummary(status, exitCode, error);
    }

    private static string ComputeSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        return new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
    }

    private static JsonNode CapabilitiesToJson(VideoWriterCapabilities capabilities)
    {
        return new JsonObject
        {
            ["encoderId"] = capabilities.EncoderId,
            ["displayName"] = capabilities.DisplayName,
            ["supportsAudioPassthrough"] = capabilities.SupportsAudioPassthrough,
            ["supportsVideoOnly"] = capabilities.SupportsVideoOnly,
            ["containers"] = ToJsonArray(capabilities.Containers),
            ["videoCodecs"] = ToJsonArray(capabilities.VideoCodecs),
        };
    }
}
