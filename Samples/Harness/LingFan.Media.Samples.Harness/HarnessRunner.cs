using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Samples.Harness;

/// <summary>Runs the headless decode loop and writes one run bundle per invocation.</summary>
internal sealed class HarnessRunner
{
    private readonly HarnessOptions _options;
    private readonly string _ffmpegDir;
    private readonly string _inputPath;
    private readonly string _configuration;
    private readonly RunBundle _bundle;
    private readonly string? _repoRoot;
    private readonly string _inputSha256;
    private readonly List<ContactTile> _tiles = new();

    public HarnessRunner(HarnessOptions options, string ffmpegDir, string inputPath, string configuration, RunBundle bundle, string? repoRoot)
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
            Sample = new SampleInfo { Id = HarnessConstants.SampleId, Name = HarnessConstants.SampleName, Version = HarnessConstants.SampleVersion },
            Build = EnvironmentCollector.CollectBuild(_configuration),
            Runtime = EnvironmentCollector.CollectRuntime(),
        };
        manifest.Config = new JsonObject
        {
            ["mode"] = "Fastest",
            ["backend"] = "ffmpeg",
            ["warmupRuns"] = _options.Warmup,
            ["measuredRuns"] = _options.Runs,
            ["sampleFrames"] = _options.SampleFrames,
            ["sampledFrom"] = _options.SampleFrames > 0 ? "dedicated capture run" : "none",
        };

        var runs = new List<RunMetrics>();
        var arrivalSamples = new List<double>();
        var checks = new List<CheckResult>();
        string status = MetricsSchema.StatusPassed;
        string? error = null;
        int exitCode = 0;

        try
        {
            var services = new ServiceCollection();
            services.AddLingFanMedia()
                .AddFFmpeg(options =>
                {
                    options.FFmpegLibraryPath = _ffmpegDir;
                    options.LogLevel = 16;
                })
                .AddHeadlessRenderer()
                .AddSilentAudioOutput();
            await using ServiceProvider provider = services.BuildServiceProvider();
            IMediaPlayerFactory factory = provider.GetRequiredService<IMediaPlayerFactory>();

            for (int i = 0; i < _options.Warmup; i++)
                await RunOnceAsync(factory, capture: false);

            // Sampling performs color conversion and PNG encoding inside the frame callback.
            // Keep it in a dedicated, unmeasured run so measured timings stay clean.
            RunResult? captureResult = null;
            if (_options.SampleFrames > 0)
                captureResult = await RunOnceAsync(factory, capture: true);

            InputInfo? inputInfo = null;
            for (int i = 0; i < _options.Runs; i++)
            {
                RunResult result = await RunOnceAsync(factory, capture: false);
                inputInfo ??= result.InputInfo;
                runs.Add(HarnessMetrics.ToRunMetrics(i, result));
                arrivalSamples.AddRange(result.FrameArrivalMs);
            }

            manifest.Input = inputInfo ?? BasicInputInfo();
            checks = HarnessMetrics.EvaluateChecks(runs, captureResult, _options.Runs);
            bool passed = checks.All(check => check.Passed);
            status = passed ? MetricsSchema.StatusPassed : MetricsSchema.StatusFailed;
            exitCode = passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            status = MetricsSchema.StatusError;
            exitCode = 2;
            error = ex.Message;
            _bundle.AddLog("error", "harness", ex.ToString());
            checks.Add(new CheckResult { Id = "run-completed", Passed = false, Detail = ex.Message });
            manifest.Input = BasicInputInfo();
        }

        if (_tiles.Count > 0)
            ContactSheet.Build(_tiles, _bundle.ContactSheetPath);
        else if (_options.SampleFrames > 0)
            _bundle.AddLog("warning", "contact-sheet", "no sampled frames were captured");

        manifest.FinishedAtUtc = DateTimeOffset.UtcNow;
        var metrics = new MetricsDocument
        {
            RunId = _bundle.RunId,
            SampleId = HarnessConstants.SampleId,
            Configuration = _configuration,
            Status = status,
            ExitCode = exitCode,
            Error = error,
            Measurement = new MeasurementInfo { WarmupRuns = _options.Warmup, MeasuredRuns = _options.Runs },
            Runs = runs,
            Aggregate = HarnessMetrics.Aggregate(runs, arrivalSamples),
            Checks = checks,
            Custom = new JsonObject(),
        };
        _bundle.Finish(manifest, metrics);
        return new RunSummary(status, exitCode, error);
    }

    private async Task<RunResult> RunOnceAsync(IMediaPlayerFactory factory, bool capture)
    {
        await using IMediaPlayer player = factory.Create();
        player.Mode = ProcessingMode.Fastest;

        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended.TrySetResult(true);
            else if (e.NewState == MediaState.Error) ended.TrySetResult(false);
        };

        long delivered = 0;
        double lastArrivalMs = -1;
        var arrivals = new List<double>();
        var peak = new PeakTracker();
        var clock = new Stopwatch();
        FrameSampler? sampler = null;

        player.VideoFrameAvailable += frame =>
        {
            long index = delivered++;
            double nowMs = clock.Elapsed.TotalMilliseconds;
            if (lastArrivalMs >= 0) arrivals.Add(nowMs - lastArrivalMs);
            lastArrivalMs = nowMs;
            peak.Update();

            if (!capture || sampler is null) return;
            if (!sampler.ShouldCapture(frame, out string reason)) return;
            if (!FrameRgbaConverter.TryConvert(frame, out RgbaImage? image, out string? convertError) || image is null)
            {
                _bundle.AddLog("warning", "frame-sampling", $"frame {index}: {convertError ?? "conversion failed"}");
                return;
            }

            _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image);
            RgbaImage thumbnail = ImageOps.DownscaleBox(image, 320);
            string label = $"#{index:D4} PTS {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}";
            _tiles.Add(new ContactTile(thumbnail, label));
        };

        clock.Start();
        await player.OpenAsync(new FileMediaSource(_inputPath), CancellationToken.None);
        TimeSpan duration = player.Duration;
        if (capture && _options.SampleFrames > 0)
            sampler = new FrameSampler(duration, _options.SampleFrames);

        InputInfo inputInfo = ReadInputInfo(player, duration);
        await player.PlayAsync();

        TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(60, duration.TotalSeconds * 3 + 10));
        Task completed = await Task.WhenAny(ended.Task, Task.Delay(timeout));
        clock.Stop();
        if (completed != ended.Task)
            throw new TimeoutException($"Playback did not finish within {timeout.TotalSeconds:F0} seconds.");
        if (!ended.Task.Result)
            throw new InvalidOperationException("Player entered the Error state.");

        long dropped = player.VideoDroppedFrames;
        double wallMs = clock.Elapsed.TotalMilliseconds;
        double throughput = wallMs > 0 ? delivered / (wallMs / 1000.0) : 0;
        peak.Update();
        await player.StopAsync(CancellationToken.None);
        return new RunResult(wallMs, throughput, delivered, dropped, delivered, peak.WorkingSet, peak.ManagedHeap, arrivals, inputInfo);
    }

    private InputInfo ReadInputInfo(IMediaPlayer player, TimeSpan duration)
    {
        IMediaSession? session = player.Session;
        MediaTrack? track = session?.VideoTracks.FirstOrDefault();
        VideoTrackInfo? info = track?.VideoInfo;
        return new InputInfo
        {
            Path = RelativeInputPath(),
            Sha256 = _inputSha256,
            Container = session?.Metadata?.ContainerFormat.ToString(),
            VideoCodec = track?.VideoCodec?.ToString(),
            Width = info?.Width,
            Height = info?.Height,
            FrameRate = info?.FrameRate,
            DurationMs = duration.TotalMilliseconds,
        };
    }

    private InputInfo BasicInputInfo() => new() { Path = RelativeInputPath(), Sha256 = _inputSha256 };

    private string RelativeInputPath()
    {
        if (_repoRoot is not null)
        {
            string root = _repoRoot.EndsWith(Path.DirectorySeparatorChar) ? _repoRoot : _repoRoot + Path.DirectorySeparatorChar;
            if (_inputPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(_repoRoot, _inputPath).Replace('\\', '/');
        }
        return Path.GetFileName(_inputPath);
    }

    private static string ComputeSha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
