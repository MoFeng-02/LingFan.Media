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

namespace LingFan.Media.Samples.DeterministicFrames;

/// <summary>Runs repeated offline decode passes, seek comparisons and reference-count observations.</summary>
internal sealed class DeterministicRunner
{
    private readonly DeterministicOptions _options;
    private readonly string _ffmpegDir;
    private readonly string _inputPath;
    private readonly string _configuration;
    private readonly RunBundle _bundle;
    private readonly string? _repoRoot;
    private readonly string _inputSha256;
    private readonly List<ContactTile> _tiles = new();
    private byte[] _frameBuffer = Array.Empty<byte>();

    public DeterministicRunner(DeterministicOptions options, string ffmpegDir, string inputPath, string configuration, RunBundle bundle, string? repoRoot)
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
            Sample = new SampleInfo { Id = DeterministicConstants.SampleId, Name = DeterministicConstants.SampleName, Version = DeterministicConstants.SampleVersion },
            Build = EnvironmentCollector.CollectBuild(_configuration),
            Runtime = EnvironmentCollector.CollectRuntime(),
        };
        var targetsJson = new JsonArray(_options.SeekTargetsMs.Select(ms => (JsonNode?)JsonValue.Create(ms)).ToArray());
        manifest.Config = new JsonObject
        {
            ["mode"] = "Fastest",
            ["backend"] = "ffmpeg",
            ["passes"] = _options.Passes,
            ["warmup"] = _options.Warmup,
            ["sampleFrames"] = _options.SampleFrames,
            ["seekTargetsMs"] = targetsJson,
            ["sampledFrom"] = _options.SampleFrames > 0 ? "dedicated capture pass" : "none",
        };

        var checks = new List<CheckResult>();
        var runs = new List<RunMetrics>();
        var pooled = new Dictionary<string, List<double>> { ["frameArrival"] = new(), ["hash"] = new() };
        string status = MetricsSchema.StatusPassed;
        string? error = null;
        int exitCode = 0;
        List<string> outputs = new();

        try
        {
            var services = new ServiceCollection();
            services.AddLingFanMedia()
                .AddFFmpeg(o => { o.FFmpegLibraryPath = _ffmpegDir; o.LogLevel = 16; })
                .AddHeadlessRenderer()
                .AddSilentAudioOutput();
            await using ServiceProvider provider = services.BuildServiceProvider();
            IMediaPlayerFactory factory = provider.GetRequiredService<IMediaPlayerFactory>();

            for (int i = 0; i < _options.Warmup; i++)
                await RunPassAsync(factory, capture: false);

            PassResult? capture = null;
            if (_options.SampleFrames > 0)
                capture = await RunPassAsync(factory, capture: true);

            var passes = new List<PassResult>();
            InputInfo? inputInfo = null;
            for (int i = 0; i < _options.Passes; i++)
            {
                PassResult pass = await RunPassAsync(factory, capture: false);
                passes.Add(pass);
                inputInfo ??= pass.InputInfo;
                runs.Add(DeterministicReport.ToRunMetrics(i, pass));
                pooled["frameArrival"].AddRange(pass.FrameArrivalMs);
                pooled["hash"].AddRange(pass.HashMs);
            }
            manifest.Input = inputInfo ?? BasicInputInfo();

            var seekChecks = new List<SeekCheck>();
            foreach (double targetMs in _options.SeekTargetsMs)
                seekChecks.Add(await SeekVerifier.VerifyAsync(factory, _inputPath, targetMs, passes[0]));

            double durationMs = inputInfo?.DurationMs ?? 0;
            double frameRate = inputInfo?.FrameRate ?? 0;
            if (frameRate <= 0) frameRate = 30;
            FrameTimeline timeline = FrameTimeline.Build(passes[0].Frames, durationMs, 1000.0 / frameRate);
            outputs = DeterministicReport.WriteOutputs(_bundle, passes, seekChecks, timeline, durationMs);
            checks = DeterministicReport.EvaluateChecks(passes, capture, seekChecks, timeline, durationMs, _options.Passes);
            bool passed = checks.All(check => check.Passed);
            status = passed ? MetricsSchema.StatusPassed : MetricsSchema.StatusFailed;
            exitCode = passed ? 0 : 1;
        }
        catch (Exception ex)
        {
            status = MetricsSchema.StatusError;
            exitCode = 2;
            error = ex.Message;
            _bundle.AddLog("error", "deterministic-frames", ex.ToString());
            checks.Add(new CheckResult { Id = "run-completed", Passed = false, Detail = ex.Message });
            manifest.Input = BasicInputInfo();
        }

        if (_tiles.Count > 0) ContactSheet.Build(_tiles, _bundle.ContactSheetPath);
        else if (_options.SampleFrames > 0) _bundle.AddLog("warning", "contact-sheet", "no sampled frames were captured");

        manifest.FinishedAtUtc = DateTimeOffset.UtcNow;
        manifest.Artifacts.Outputs = outputs;
        var custom = new JsonObject
        {
            ["outputs"] = new JsonArray(outputs.Select(path => (JsonNode?)JsonValue.Create(path)).ToArray()),
            ["passCount"] = runs.Count,
            ["framesPerPass"] = runs.Count > 0 ? runs[0].FramesDelivered : 0,
        };
        var metrics = new MetricsDocument
        {
            RunId = _bundle.RunId,
            SampleId = DeterministicConstants.SampleId,
            Configuration = _configuration,
            Status = status,
            ExitCode = exitCode,
            Error = error,
            Measurement = new MeasurementInfo { WarmupRuns = _options.Warmup, MeasuredRuns = _options.Passes },
            Runs = runs,
            Aggregate = DeterministicReport.Aggregate(runs, pooled),
            Checks = checks,
            Custom = custom,
        };
        _bundle.Finish(manifest, metrics);
        return new RunSummary(status, exitCode, error);
    }

    private async Task<PassResult> RunPassAsync(IMediaPlayerFactory factory, bool capture)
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
        double durationMs = 0;
        bool midCloned = false;
        var arrivals = new List<double>();
        var hashMs = new List<double>();
        var frames = new List<FrameMetadata>();
        var held = new List<(VideoFrame Clone, IShareableFrameResource Resource, int Index, double PtsMs, int RefAfterClone)>();
        var cloneRecords = new List<CloneRecord>();
        var peak = new PeakTracker();
        var clock = new Stopwatch();
        FrameSampler? sampler = null;
        bool capturePass = capture && _options.SampleFrames > 0;
        InputInfo? inputInfo = null;

        player.VideoFrameAvailable += frame =>
        {
            int index = (int)delivered++;
            double nowMs = clock.Elapsed.TotalMilliseconds;
            if (lastArrivalMs >= 0) arrivals.Add(nowMs - lastArrivalMs);
            lastArrivalMs = nowMs;
            peak.Update();

            long t0 = Stopwatch.GetTimestamp();
            if (!FrameHash.TryCompute(frame, out string hash, out string? hashError))
                _bundle.AddLog("warning", "frame-hash", $"frame {index}: {hashError}");
            hashMs.Add(DeterministicConstants.TicksToMs(Stopwatch.GetTimestamp() - t0));
            frames.Add(new FrameMetadata(index, frame.Timestamp.TotalMilliseconds, frame.Duration.TotalMilliseconds, frame.KeyFrame, frame.Width, frame.Height, frame.Format.ToString(), frame.RotationDegrees, hash));

            if (index == 0 || (!midCloned && durationMs > 0 && frame.Timestamp.TotalMilliseconds >= durationMs * 0.5))
            {
                if (index != 0) midCloned = true;
                if (frame.TryClone(out VideoFrame? clone) && clone is not null && clone.Resource is IShareableFrameResource shareable)
                    held.Add((clone, shareable, index, frame.Timestamp.TotalMilliseconds, shareable.RefCount));
                else
                    cloneRecords.Add(new CloneRecord(index, frame.Timestamp.TotalMilliseconds, false, 0, 0, 0));
            }

            if (capturePass && sampler is not null && sampler.ShouldCapture(frame, out string reason))
            {
                if (FrameRgbaConverter.TryConvert(frame, _frameBuffer, out int width, out int height, out string? convertError))
                {
                    var image = new RgbaImage(width, height, _frameBuffer);
                    _bundle.WriteSampleFrame(index, frame.Timestamp, frame.Duration, reason, image);
                    _tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} PTS {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                }
                else
                {
                    _bundle.AddLog("warning", "frame-sampling", $"frame {index}: {convertError}");
                }
            }
        };

        clock.Start();
        await player.OpenAsync(new FileMediaSource(_inputPath), CancellationToken.None);
        TimeSpan duration = player.Duration;
        durationMs = duration.TotalMilliseconds;
        if (capturePass) sampler = new FrameSampler(duration, _options.SampleFrames);

        IMediaSession? session = player.Session;
        MediaTrack? track = session?.VideoTracks.FirstOrDefault();
        VideoTrackInfo? info = track?.VideoInfo;
        if (info is not null && info.Width > 0 && info.Height > 0)
            _frameBuffer = new byte[info.Width * info.Height * 4];
        inputInfo = new InputInfo
        {
            Path = RelativeInputPath(),
            Sha256 = _inputSha256,
            Container = session?.Metadata?.ContainerFormat.ToString(),
            VideoCodec = track?.VideoCodec?.ToString(),
            Width = info?.Width,
            Height = info?.Height,
            FrameRate = info?.FrameRate,
            DurationMs = durationMs,
        };

        await player.PlayAsync();
        TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(60, duration.TotalSeconds * 3 + 10));
        Task completed = await Task.WhenAny(ended.Task, Task.Delay(timeout));
        if (completed != ended.Task) throw new TimeoutException($"Decode pass did not finish within {timeout.TotalSeconds:F0} seconds.");
        if (!ended.Task.Result) throw new InvalidOperationException("Player entered the Error state.");

        long dropped = player.VideoDroppedFrames;
        clock.Stop();
        double wallMs = clock.Elapsed.TotalMilliseconds;
        double throughput = wallMs > 0 ? delivered / (wallMs / 1000.0) : 0;
        peak.Update();

        foreach (var item in held)
        {
            int before = item.Resource.RefCount;
            item.Clone.Dispose();
            int after = item.Resource.RefCount;
            cloneRecords.Add(new CloneRecord(item.Index, item.PtsMs, true, item.RefAfterClone, before, after));
        }
        cloneRecords.Sort((a, b) => a.FrameIndex.CompareTo(b.FrameIndex));
        await player.StopAsync(CancellationToken.None);

        return new PassResult(wallMs, throughput, delivered, dropped, peak.WorkingSet, peak.ManagedHeap, arrivals, hashMs, frames, cloneRecords, inputInfo);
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
