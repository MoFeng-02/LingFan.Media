using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.GPUShare.D3D11;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.Video;
using LingFan.Media.Renderers.D3D11;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Runs the colour grading effect over real video frames and writes encoded output plus a run bundle.</summary>
internal sealed class EffectSimpleRunner
{
    private readonly EffectSimpleOptions _options;
    private readonly string _ffmpegDir;
    private readonly string _inputPath;
    private readonly string _configuration;
    private readonly RunBundle _bundle;
    private readonly string? _repoRoot;
    private readonly string _inputSha256;
    private readonly ColorGradeParameters _parameters;
    private readonly List<ContactTile> _tiles = new();
    private readonly List<string> _outputs = new();
    private readonly List<string> _measuredDigests = new();
    private string? _captureDigest;
    private long? _captureFrames;
    private ParityStats? _captureParity;

    public EffectSimpleRunner(EffectSimpleOptions options, string ffmpegDir, string inputPath, string configuration, RunBundle bundle, string? repoRoot)
    {
        _options = options;
        _ffmpegDir = ffmpegDir;
        _inputPath = inputPath;
        _configuration = configuration;
        _bundle = bundle;
        _repoRoot = repoRoot;
        _inputSha256 = ComputeSha256(inputPath);
        _parameters = new ColorGradeParameters { Brightness = options.Brightness, Contrast = options.Contrast, Saturation = options.Saturation };
    }

    public async Task<RunSummary> RunAsync()
    {
        var manifest = new ManifestDocument
        {
            RunId = _bundle.RunId,
            StartedAtUtc = _bundle.StartedAtUtc,
            Sample = new SampleInfo { Id = EffectSimpleConstants.SampleId, Name = EffectSimpleConstants.SampleName, Version = EffectSimpleConstants.SampleVersion },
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
            ["accel"] = _options.Accel,
            ["bitrateKbps"] = _options.BitrateKbps,
            ["brightness"] = _options.Brightness,
            ["contrast"] = _options.Contrast,
            ["saturation"] = _options.Saturation,
            ["warmupRuns"] = _options.Warmup,
            ["measuredRuns"] = _options.Runs,
            ["sampleFrames"] = _options.SampleFrames,
            ["sampledFrom"] = _options.SampleFrames > 0 ? "dedicated capture run" : "none",
        };

        EffectRunExecutor? executor = null;
        D3D11GpuFrameProcessor? processor = null;
        string? processorError = null;
        var checks = new List<CheckResult>();
        foreach (EffectInvariantResult invariant in ColorGradeInvariants.Run())
            checks.Add(new CheckResult { Id = invariant.Id, Passed = invariant.Passed, Detail = invariant.Detail });

        var runs = new List<RunMetrics>();
        var results = new List<EffectRunResult>();
        var pooled = new Dictionary<string, List<double>>
        {
            ["frameArrival"] = new(), ["convert"] = new(), ["effect"] = new(), ["gpu"] = new(), ["gpuSubmit"] = new(),
            ["gpuReadback"] = new(), ["cpuGrade"] = new(), ["encodeWrite"] = new(), ["encode"] = new(),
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
            MediaBuilder builder = services.AddLingFanMedia()
                .AddFFmpeg(o => { o.FFmpegLibraryPath = _ffmpegDir; o.LogLevel = 16; });
            if (_options.Accel == "gpu") builder.AddD3D11Renderer();
            builder.AddHeadlessRenderer().AddSilentAudioOutput();
            await using ServiceProvider provider = services.BuildServiceProvider();
            if (_options.Accel == "gpu")
            {
                IGpuDeviceContext gpuContext = provider.GetRequiredService<IGpuDeviceContext>();
                await gpuContext.InitializeAsync(CancellationToken.None);
                if (!D3D11GpuFrameProcessor.TryCreate(gpuContext, ColorGradeGpuStage.CreateDescriptor(), out processor, out processorError))
                    processor = null;
            }
            IMediaPlayerFactory playerFactory = provider.GetRequiredService<IMediaPlayerFactory>();
            executor = new EffectRunExecutor(_options, _bundle, _inputPath, _inputSha256, _repoRoot, _parameters, _tiles, processor);

            for (int i = 0; i < _options.Warmup; i++)
                await executor.RunOnceAsync(playerFactory, videoFactory, capture: false, "result-warmup");

            if (_options.SampleFrames > 0)
            {
                (EffectRunResult capture, string captureOutput) = await executor.RunOnceAsync(playerFactory, videoFactory, capture: true, "result-capture");
                _outputs.Add(captureOutput);
                _captureDigest = capture.OutputDigest;
                _captureFrames = capture.FramesDelivered;
                _captureParity = capture.Parity;
            }

            InputInfo? inputInfo = null;
            string? firstMeasuredOutput = null;
            for (int i = 0; i < _options.Runs; i++)
            {
                (EffectRunResult result, string relativeOutput) = await executor.RunOnceAsync(playerFactory, videoFactory, capture: false, $"result-{i}");
                _outputs.Add(relativeOutput);
                inputInfo ??= result.InputInfo;
                firstMeasuredOutput ??= Path.Combine(_bundle.RunDirectory, relativeOutput);
                _measuredDigests.Add(result.OutputDigest);
                results.Add(result);
                runs.Add(EffectSimpleMetrics.ToRunMetrics(i, result));
                pooled["frameArrival"].AddRange(result.FrameArrivalMs);
                pooled["convert"].AddRange(result.ConvertMs);
                pooled["effect"].AddRange(result.GpuMs.Count > 0 ? result.GpuMs : result.EffectMs);
                pooled["gpu"].AddRange(result.GpuMs);
                pooled["gpuSubmit"].AddRange(result.GpuSubmitMs);
                pooled["gpuReadback"].AddRange(result.GpuReadbackMs);
                pooled["cpuGrade"].AddRange(result.EffectMs);
                pooled["encodeWrite"].AddRange(result.EncodeWriteMs);
                pooled["encode"].Add(result.EncodeFinalizeMs);
            }
            manifest.Input = inputInfo ?? executor.BasicInputInfo();

            long decodedFrames = firstMeasuredOutput is null ? -1 : await executor.CountDecodedFramesAsync(playerFactory, firstMeasuredOutput);
            checks.AddRange(EffectSimpleMetrics.EvaluateChecks(runs, _options.Runs, _captureFrames, _captureDigest, _measuredDigests, _outputs, _bundle.RunDirectory, decodedFrames));
            if (_options.Accel == "gpu")
            {
                bool gpuUsed = results.Any(result => result.GpuFrames > 0);
                if (gpuUsed && _captureParity is not null)
                {
                    ParityStats parity = _captureParity;
                    checks.Add(new CheckResult
                    {
                        Id = "gpu-cpu-parity",
                        Passed = parity.FramesCompared > 0 && parity.ChannelSamples > 0 && parity.MeanAbsDiff <= 1.0 && parity.MaxAbsDiff <= 3,
                        Detail = $"frames={parity.FramesCompared} channels={parity.ChannelSamples} meanAbsDiff={parity.MeanAbsDiff:0.####} maxAbsDiff={parity.MaxAbsDiff}",
                    });
                }
                else if (!gpuUsed)
                {
                    string reason = results.SelectMany(result => result.FallbackReasons).FirstOrDefault() ?? processorError ?? "no reason recorded";
                    checks.Add(new CheckResult
                    {
                        Id = "gpu-fallback-recorded",
                        Passed = results.All(result => result.FallbackReasons.Count > 0),
                        Detail = $"gpuFrames=0 cpuFrames=[{string.Join(",", results.Select(result => result.CpuFrames))}] reason={reason}",
                    });
                }
            }
            bool passed = checks.All(check => check.Passed);
            status = passed ? MetricsSchema.StatusPassed : MetricsSchema.StatusFailed;
            exitCode = passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            status = MetricsSchema.StatusError;
            exitCode = 2;
            error = ex.Message;
            _bundle.AddLog("error", "effects.simple", ex.ToString());
            checks.Add(new CheckResult { Id = "run-completed", Passed = false, Detail = ex.Message });
            manifest.Input = executor?.BasicInputInfo() ?? new InputInfo { Path = Path.GetFileName(_inputPath), Sha256 = _inputSha256 };
        }
        finally
        {
            processor?.Dispose();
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
            ["accel"] = new JsonObject
            {
                ["requested"] = _options.Accel,
                ["effective"] = _options.Accel != "gpu" ? "cpu" : results.Any(r => r.GpuFrames > 0) ? "gpu" : "cpu-fallback",
                ["processorAvailable"] = processor is null ? null : true,
                ["processorError"] = processorError,
                ["gpuFrames"] = new JsonArray(results.Select(r => (JsonNode?)JsonValue.Create(r.GpuFrames)).ToArray()),
                ["cpuFrames"] = new JsonArray(results.Select(r => (JsonNode?)JsonValue.Create(r.CpuFrames)).ToArray()),
                ["fallbackReasons"] = ToJsonArray(results.SelectMany(r => r.FallbackReasons).Distinct()),
                ["parity"] = _captureParity is null ? null : new JsonObject
                {
                    ["framesCompared"] = _captureParity.FramesCompared,
                    ["channelSamples"] = _captureParity.ChannelSamples,
                    ["meanAbsDiff"] = _captureParity.MeanAbsDiff,
                    ["maxAbsDiff"] = _captureParity.MaxAbsDiff,
                },
            },
        };
        var metrics = new MetricsDocument
        {
            RunId = _bundle.RunId,
            SampleId = EffectSimpleConstants.SampleId,
            Configuration = _configuration,
            Status = status,
            ExitCode = exitCode,
            Error = error,
            Measurement = new MeasurementInfo { WarmupRuns = _options.Warmup, MeasuredRuns = _options.Runs },
            Runs = runs,
            Aggregate = EffectSimpleMetrics.Aggregate(runs, pooled),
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
