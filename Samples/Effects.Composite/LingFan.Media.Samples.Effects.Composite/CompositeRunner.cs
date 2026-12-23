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

namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Runs the chained composite effect over real video frames and writes encoded output plus a run bundle.</summary>
internal sealed class CompositeRunner
{
    private readonly CompositeOptions _options;
    private readonly string _ffmpegDir;
    private readonly string _inputPath;
    private readonly string _foregroundPath;
    private readonly string _configuration;
    private readonly RunBundle _bundle;
    private readonly string? _repoRoot;
    private readonly string _inputSha256;
    private readonly string _foregroundSha256;
    private readonly CompositeChainParameters _chain;
    private readonly List<ContactTile> _tiles = new();
    private readonly List<string> _outputs = new();
    private readonly List<string> _measuredDigests = new();
    private string? _captureDigest;
    private long? _captureFrames;

    public CompositeRunner(CompositeOptions options, string ffmpegDir, string inputPath, string foregroundPath,
        string configuration, RunBundle bundle, string? repoRoot)
    {
        _options = options;
        _ffmpegDir = ffmpegDir;
        _inputPath = inputPath;
        _foregroundPath = foregroundPath;
        _configuration = configuration;
        _bundle = bundle;
        _repoRoot = repoRoot;
        _inputSha256 = ComputeSha256(inputPath);
        _foregroundSha256 = ComputeSha256(foregroundPath);
        _chain = new CompositeChainParameters
        {
            Grade = new ColorGradeParameters { Brightness = options.Brightness, Contrast = options.Contrast, Saturation = options.Saturation },
            BlurRadius = options.BlurRadius,
            VignetteStrength = options.VignetteStrength,
            VignetteStart = options.VignetteStart,
        };
    }

    public async Task<RunSummary> RunAsync()
    {
        var manifest = new ManifestDocument
        {
            RunId = _bundle.RunId,
            StartedAtUtc = _bundle.StartedAtUtc,
            Sample = new SampleInfo { Id = CompositeConstants.SampleId, Name = CompositeConstants.SampleName, Version = CompositeConstants.SampleVersion },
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
            ["brightness"] = _options.Brightness,
            ["contrast"] = _options.Contrast,
            ["saturation"] = _options.Saturation,
            ["blurRadius"] = _options.BlurRadius,
            ["vignetteStrength"] = _options.VignetteStrength,
            ["vignetteStart"] = _options.VignetteStart,
            ["pipWidth"] = _options.PipWidth,
            ["margin"] = _options.Margin,
            ["watermark"] = _options.Watermark,
            ["foregroundSha256"] = _foregroundSha256,
            ["warmupRuns"] = _options.Warmup,
            ["measuredRuns"] = _options.Runs,
            ["sampleFrames"] = _options.SampleFrames,
            ["sampledFrom"] = _options.SampleFrames > 0 ? "dedicated capture run" : "none",
        };

        var executor = new CompositeRunExecutor(_options, _bundle, _inputPath, _foregroundPath, _inputSha256, _foregroundSha256, _repoRoot, _chain, _tiles);
        var checks = new List<CheckResult>();
        foreach (EffectInvariantResult invariant in ColorGradeInvariants.Run())
            checks.Add(new CheckResult { Id = invariant.Id, Passed = invariant.Passed, Detail = invariant.Detail });
        foreach (EffectInvariantResult invariant in CompositeInvariants.Run())
            checks.Add(new CheckResult { Id = invariant.Id, Passed = invariant.Passed, Detail = invariant.Detail });

        var runs = new List<RunMetrics>();
        var results = new List<CompositeRunResult>();
        var pooled = new Dictionary<string, List<double>>
        {
            ["frameArrival"] = new(), ["convert"] = new(), ["grade"] = new(), ["blur"] = new(), ["vignette"] = new(),
            ["overlay"] = new(), ["effect"] = new(), ["encodeWrite"] = new(), ["encode"] = new(), ["foregroundDecode"] = new(),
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
                (CompositeRunResult capture, string captureOutput) = await executor.RunOnceAsync(playerFactory, videoFactory, capture: true, "result-capture");
                _outputs.Add(captureOutput);
                _captureDigest = capture.OutputDigest;
                _captureFrames = capture.FramesDelivered;
            }

            InputInfo? inputInfo = null;
            string? firstMeasuredOutput = null;
            for (int i = 0; i < _options.Runs; i++)
            {
                (CompositeRunResult result, string relativeOutput) = await executor.RunOnceAsync(playerFactory, videoFactory, capture: false, $"result-{i}");
                _outputs.Add(relativeOutput);
                inputInfo ??= result.InputInfo;
                firstMeasuredOutput ??= Path.Combine(_bundle.RunDirectory, relativeOutput);
                _measuredDigests.Add(result.OutputDigest);
                results.Add(result);
                runs.Add(CompositeMetrics.ToRunMetrics(i, result));
                pooled["frameArrival"].AddRange(result.FrameArrivalMs);
                pooled["convert"].AddRange(result.ConvertMs);
                pooled["grade"].AddRange(result.GradeMs);
                pooled["blur"].AddRange(result.BlurMs);
                pooled["vignette"].AddRange(result.VignetteMs);
                pooled["overlay"].AddRange(result.OverlayMs);
                for (int f = 0; f < result.GradeMs.Count; f++)
                    pooled["effect"].Add(result.GradeMs[f] + result.BlurMs[f] + result.VignetteMs[f] + result.OverlayMs[f]);
                pooled["encodeWrite"].AddRange(result.EncodeWriteMs);
                pooled["encode"].Add(result.EncodeFinalizeMs);
                pooled["foregroundDecode"].Add(result.ForegroundDecodeMs);
            }
            manifest.Input = inputInfo ?? executor.BasicInputInfo();

            long decodedFrames = firstMeasuredOutput is null ? -1 : await executor.CountDecodedFramesAsync(playerFactory, firstMeasuredOutput);
            checks.AddRange(CompositeMetrics.EvaluateChecks(runs, results, _options.Runs, _captureFrames, _captureDigest, _measuredDigests, _outputs, _bundle.RunDirectory, decodedFrames));
            bool passed = checks.All(check => check.Passed);
            status = passed ? MetricsSchema.StatusPassed : MetricsSchema.StatusFailed;
            exitCode = passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            status = MetricsSchema.StatusError;
            exitCode = 2;
            error = ex.Message;
            _bundle.AddLog("error", "effects.composite", ex.ToString());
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
            ["chain"] = new JsonObject
            {
                ["stages"] = new JsonArray("color-grade", "box-blur", "vignette"),
                ["blurRadius"] = _options.BlurRadius,
                ["vignetteStrength"] = _options.VignetteStrength,
                ["vignetteStart"] = _options.VignetteStart,
                ["pipWidth"] = _options.PipWidth,
                ["margin"] = _options.Margin,
                ["watermark"] = _options.Watermark,
            },
            ["foreground"] = results.Count == 0 ? null : new JsonObject
            {
                ["frames"] = results[0].ForegroundFrames,
                ["decodeMs"] = results[0].ForegroundDecodeMs,
                ["maxPtsDistanceMs"] = results.Max(r => r.MaxForegroundPtsDistanceMs),
                ["sha256"] = _foregroundSha256,
            },
        };
        var metrics = new MetricsDocument
        {
            RunId = _bundle.RunId,
            SampleId = CompositeConstants.SampleId,
            Configuration = _configuration,
            Status = status,
            ExitCode = exitCode,
            Error = error,
            Measurement = new MeasurementInfo { WarmupRuns = _options.Warmup, MeasuredRuns = _options.Runs },
            Runs = runs,
            Aggregate = CompositeMetrics.Aggregate(runs, pooled),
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
