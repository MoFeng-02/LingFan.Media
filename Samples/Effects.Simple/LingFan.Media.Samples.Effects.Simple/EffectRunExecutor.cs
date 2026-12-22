using System.Diagnostics;
using System.Security.Cryptography;
using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.Video;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Executes one decode-effect-encode run and collects stage timings and sampled frames.</summary>
internal sealed class EffectRunExecutor
{
    private readonly EffectSimpleOptions _options;
    private readonly RunBundle _bundle;
    private readonly string _inputPath;
    private readonly string _inputSha256;
    private readonly string? _repoRoot;
    private readonly ColorGradeParameters _parameters;
    private readonly List<ContactTile> _tiles;
    private byte[] _frameBuffer = Array.Empty<byte>();

    public EffectRunExecutor(EffectSimpleOptions options, RunBundle bundle, string inputPath, string inputSha256, string? repoRoot, ColorGradeParameters parameters, List<ContactTile> tiles)
    {
        _options = options;
        _bundle = bundle;
        _inputPath = inputPath;
        _inputSha256 = inputSha256;
        _repoRoot = repoRoot;
        _parameters = parameters;
        _tiles = tiles;
    }

    public async Task<(EffectRunResult Result, string RelativeOutput)> RunOnceAsync(IMediaPlayerFactory playerFactory, IVideoWriterFactory videoFactory, bool capture, string outputStem)
    {
        await using IMediaPlayer player = playerFactory.Create();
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
        var convertMs = new List<double>();
        var effectMs = new List<double>();
        var writeMs = new List<double>();
        var conversionErrors = new List<string>();
        var peak = new PeakTracker();
        var clock = new Stopwatch();
        var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        FrameSampler? sampler = null;
        IVideoWriter? writer = null;
        bool captureRun = capture && _options.SampleFrames > 0;
        string outputRelative = "";
        double encodeFinalizeMs = 0;
        long framesOutput = 0;

        try
        {
            player.VideoFrameAvailable += frame =>
            {
                long index = delivered++;
                double nowMs = clock.Elapsed.TotalMilliseconds;
                if (lastArrivalMs >= 0) arrivals.Add(nowMs - lastArrivalMs);
                lastArrivalMs = nowMs;
                peak.Update();

                long t0 = Stopwatch.GetTimestamp();
                if (!FrameRgbaConverter.TryConvert(frame, _frameBuffer, out int width, out int height, out string? convertError))
                {
                    conversionErrors.Add($"frame {index}: {convertError}");
                    return;
                }
                long t1 = Stopwatch.GetTimestamp();
                convertMs.Add(EffectSimpleConstants.TicksToMs(t1 - t0));
                var image = new RgbaImage(width, height, _frameBuffer);

                bool sampled = false;
                string reason = "";
                if (captureRun && sampler is not null && sampler.ShouldCapture(frame, out reason))
                {
                    sampled = true;
                    _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image, "input");
                    _tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} IN  {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                }

                long t2 = Stopwatch.GetTimestamp();
                ColorGradeEffect.ApplyInPlace(image, _parameters);
                long t3 = Stopwatch.GetTimestamp();
                effectMs.Add(EffectSimpleConstants.TicksToMs(t3 - t2));

                writer!.WriteFrame(image, frame.Timestamp);
                long t4 = Stopwatch.GetTimestamp();
                writeMs.Add(EffectSimpleConstants.TicksToMs(t4 - t3));
                framesOutput++;

                RgbaImage thumbnail = ImageOps.DownscaleBox(image, 160);
                digest.AppendData(thumbnail.Pixels);

                if (sampled)
                {
                    _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image, "output");
                    _tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} OUT {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                }
            };

            clock.Start();
            await player.OpenAsync(new FileMediaSource(_inputPath), CancellationToken.None);
            TimeSpan duration = player.Duration;
            if (captureRun) sampler = new FrameSampler(duration, _options.SampleFrames);

            IMediaSession? session = player.Session;
            MediaTrack? track = session?.VideoTracks.FirstOrDefault();
            VideoTrackInfo? info = track?.VideoInfo;
            int frameWidth = info?.Width ?? 0;
            int frameHeight = info?.Height ?? 0;
            double frameRate = info?.FrameRate ?? 0;
            if (frameWidth <= 0 || frameHeight <= 0) throw new InvalidOperationException("Video track dimensions are unavailable.");
            if ((frameWidth & 1) != 0 || (frameHeight & 1) != 0)
                throw new NotSupportedException($"Even frame dimensions are required; got {frameWidth}x{frameHeight}.");
            if (frameRate <= 0) frameRate = 30;
            _frameBuffer = new byte[frameWidth * frameHeight * 4];

            var inputInfo = new InputInfo
            {
                Path = RelativeInputPath(),
                Sha256 = _inputSha256,
                Container = session?.Metadata?.ContainerFormat.ToString(),
                VideoCodec = track?.VideoCodec?.ToString(),
                Width = frameWidth,
                Height = frameHeight,
                FrameRate = frameRate,
                DurationMs = duration.TotalMilliseconds,
            };

            string extension = _options.Container == "webm" ? ".webm" : ".mp4";
            outputRelative = "output/" + outputStem + extension;
            writer = videoFactory.Create(new VideoWriterRequest
            {
                OutputPath = Path.Combine(_bundle.OutputDirectory, outputStem + extension),
                Width = frameWidth,
                Height = frameHeight,
                FrameRate = frameRate,
                Container = _options.Container,
                VideoCodec = _options.VideoCodec,
                AudioMode = _options.AudioMode,
                AudioSourcePath = _inputPath,
                BitrateKbps = _options.BitrateKbps,
            });

            await player.PlayAsync();
            TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(120, duration.TotalSeconds * 6 + 30));
            Task completed = await Task.WhenAny(ended.Task, Task.Delay(timeout));
            if (completed != ended.Task)
                throw new TimeoutException($"Playback did not finish within {timeout.TotalSeconds:F0} seconds.");
            if (!ended.Task.Result) throw new InvalidOperationException("Player entered the Error state.");

            long dropped = player.VideoDroppedFrames;
            long finalizeStart = Stopwatch.GetTimestamp();
            await writer.CompleteAsync();
            encodeFinalizeMs = EffectSimpleConstants.TicksToMs(Stopwatch.GetTimestamp() - finalizeStart);
            await writer.DisposeAsync();
            writer = null;
            clock.Stop();
            double wallMs = clock.Elapsed.TotalMilliseconds;
            double throughput = wallMs > 0 ? delivered / (wallMs / 1000.0) : 0;
            peak.Update();
            await player.StopAsync(CancellationToken.None);

            string outputDigest = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            if (conversionErrors.Count > 0)
                _bundle.AddLog("warning", "frame-conversion", string.Join("; ", conversionErrors.Take(5)));

            var result = new EffectRunResult(wallMs, throughput, delivered, dropped, framesOutput, peak.WorkingSet, peak.ManagedHeap, arrivals, convertMs, effectMs, writeMs, encodeFinalizeMs, outputDigest, outputRelative, inputInfo);
            return (result, outputRelative);
        }
        catch
        {
            if (writer is not null) await writer.DisposeAsync();
            digest.Dispose();
            throw;
        }
    }

    public async Task<long> CountDecodedFramesAsync(IMediaPlayerFactory factory, string path)
    {
        await using IMediaPlayer player = factory.Create();
        player.Mode = ProcessingMode.Fastest;
        long count = 0;
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended.TrySetResult(true);
            else if (e.NewState == MediaState.Error) ended.TrySetResult(false);
        };
        player.VideoFrameAvailable += _ => count++;
        await player.OpenAsync(new FileMediaSource(path), CancellationToken.None);
        await player.PlayAsync();
        Task completed = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(120)));
        if (completed != ended.Task || !ended.Task.Result)
            throw new InvalidOperationException($"Verification decode did not finish for {Path.GetFileName(path)}.");
        await player.StopAsync(CancellationToken.None);
        return count;
    }

    public InputInfo BasicInputInfo() => new() { Path = RelativeInputPath(), Sha256 = _inputSha256 };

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
}
