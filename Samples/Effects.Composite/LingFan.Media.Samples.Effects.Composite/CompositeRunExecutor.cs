using System.Diagnostics;
using System.Security.Cryptography;
using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.Video;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Executes one composite run: foreground preparation, main decode, chained effect and overlay, encode.</summary>
internal sealed partial class CompositeRunExecutor
{
    private readonly CompositeOptions _options;
    private readonly RunBundle _bundle;
    private readonly string _inputPath;
    private readonly string _foregroundPath;
    private readonly string _inputSha256;
    private readonly string _foregroundSha256;
    private readonly string? _repoRoot;
    private readonly CompositeChainParameters _chain;
    private readonly List<ContactTile> _tiles;
    private readonly RgbaImage? _badge;
    private readonly byte[] _badgeMask;
    private byte[] _frameBuffer = Array.Empty<byte>();
    private byte[] _blurScratch = Array.Empty<byte>();
    private byte[] _pipMask = Array.Empty<byte>();

    public CompositeRunExecutor(CompositeOptions options, RunBundle bundle, string inputPath, string foregroundPath,
        string inputSha256, string foregroundSha256, string? repoRoot, CompositeChainParameters chain, List<ContactTile> tiles)
    {
        _options = options;
        _bundle = bundle;
        _inputPath = inputPath;
        _foregroundPath = foregroundPath;
        _inputSha256 = inputSha256;
        _foregroundSha256 = foregroundSha256;
        _repoRoot = repoRoot;
        _chain = chain;
        _tiles = tiles;
        if (!string.IsNullOrWhiteSpace(options.Watermark))
        {
            _badge = OverlayEffect.CreateBadge(options.Watermark, 2, 150, 235);
            _badgeMask = OverlayEffect.CreateRoundedRectMask(_badge.Width, _badge.Height, 8);
        }
        else
        {
            _badgeMask = Array.Empty<byte>();
        }
    }

    public async Task<(CompositeRunResult Result, string RelativeOutput)> RunOnceAsync(
        IMediaPlayerFactory playerFactory, IVideoWriterFactory videoFactory, bool capture, string outputStem)
    {
        var clock = Stopwatch.StartNew();
        ForegroundDecodeResult foreground = await ForegroundDecoder.DecodeAsync(
            playerFactory, _foregroundPath, _foregroundSha256, _options.PipWidth, _repoRoot, _bundle);

        IMediaPlayer player = playerFactory.Create();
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
        var gradeMs = new List<double>();
        var blurMs = new List<double>();
        var vignetteMs = new List<double>();
        var overlayMs = new List<double>();
        var writeMs = new List<double>();
        var conversionErrors = new List<string>();
        var mainLedger = new List<CloneLedgerEntry>();
        var mainShareables = new List<IShareableFrameResource>();
        int mainCloneFailures = 0;
        long foregroundMatched = 0;
        double maxForegroundDistanceMs = 0;
        var peak = new PeakTracker();
        var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        FrameSampler? sampler = null;
        IVideoWriter? writer = null;
        bool captureRun = capture && _options.SampleFrames > 0;
        string outputRelative = "";
        double encodeFinalizeMs = 0;
        long framesOutput = 0;
        InputInfo? inputInfo = null;
        bool playerDisposed = false;

        try
        {
            player.VideoFrameAvailable += frame =>
            {
                long index = delivered++;
                double nowMs = clock.Elapsed.TotalMilliseconds;
                if (lastArrivalMs >= 0) arrivals.Add(nowMs - lastArrivalMs);
                lastArrivalMs = nowMs;
                peak.Update();

                if (!frame.TryClone(out VideoFrame? clone) || clone is null || clone.Resource is not IShareableFrameResource shareable)
                {
                    clone?.Dispose();
                    mainCloneFailures++;
                    return;
                }
                int refAfterClone = shareable.RefCount;
                int refAfterRelease;
                bool sampled = false;
                string reason = "";
                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    if (!FrameRgbaConverter.TryConvert(clone, _frameBuffer, out int width, out int height, out string? convertError))
                    {
                        conversionErrors.Add($"frame {index}: {convertError}");
                        return;
                    }
                    convertMs.Add(CompositeConstants.TicksToMs(Stopwatch.GetTimestamp() - t0));
                    var image = new RgbaImage(width, height, _frameBuffer);

                    int fgIndex = FindNearest(foreground.Timestamps, frame.Timestamp, out double distanceMs);
                    foregroundMatched++;
                    if (distanceMs > maxForegroundDistanceMs) maxForegroundDistanceMs = distanceMs;

                    if (captureRun && sampler is not null && sampler.ShouldCapture(frame, out reason))
                    {
                        sampled = true;
                        _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image, "input");
                        _tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} IN  {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                        _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, foreground.Thumbnails[fgIndex], "foreground");
                    }

                    long t1 = Stopwatch.GetTimestamp();
                    ColorGradeEffect.ApplyInPlace(image, _chain.Grade);
                    long t2 = Stopwatch.GetTimestamp();
                    gradeMs.Add(CompositeConstants.TicksToMs(t2 - t1));
                    BoxBlurEffect.ApplyInPlace(image, _chain.BlurRadius, _blurScratch);
                    long t3 = Stopwatch.GetTimestamp();
                    blurMs.Add(CompositeConstants.TicksToMs(t3 - t2));
                    VignetteEffect.ApplyInPlace(image, _chain.VignetteStrength, _chain.VignetteStart);
                    long t4 = Stopwatch.GetTimestamp();
                    vignetteMs.Add(CompositeConstants.TicksToMs(t4 - t3));

                    RgbaImage pip = foreground.Thumbnails[fgIndex];
                    OverlayEffect.CompositeMaskedInPlace(image, pip, _pipMask,
                        image.Width - _options.Margin - pip.Width, image.Height - _options.Margin - pip.Height);
                    if (_badge is not null)
                        OverlayEffect.CompositeMaskedInPlace(image, _badge, _badgeMask, _options.Margin, _options.Margin);
                    overlayMs.Add(CompositeConstants.TicksToMs(Stopwatch.GetTimestamp() - t4));

                    long t5 = Stopwatch.GetTimestamp();
                    writer!.WriteFrame(image, frame.Timestamp);
                    writeMs.Add(CompositeConstants.TicksToMs(Stopwatch.GetTimestamp() - t5));
                    framesOutput++;

                    RgbaImage thumbnail = ImageOps.DownscaleBox(image, 160);
                    digest.AppendData(thumbnail.Pixels);
                    if (sampled)
                    {
                        _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image, "output");
                        _tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} OUT {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                    }
                }
                finally
                {
                    clone.Dispose();
                    refAfterRelease = shareable.RefCount;
                    mainLedger.Add(new CloneLedgerEntry((int)index, frame.Timestamp.TotalMilliseconds, refAfterClone, refAfterRelease, 0));
                    mainShareables.Add(shareable);
                }
            };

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
            _blurScratch = new byte[_frameBuffer.Length];
            int pipWidth = foreground.Thumbnails[0].Width;
            int pipHeight = foreground.Thumbnails[0].Height;
            _pipMask = OverlayEffect.CreateRoundedRectMask(pipWidth, pipHeight, OverlayEffect.PipCornerRadius);
            inputInfo = new InputInfo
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
            TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(180, duration.TotalSeconds * 8 + 60));
            Task completed = await Task.WhenAny(ended.Task, Task.Delay(timeout));
            if (completed != ended.Task)
                throw new TimeoutException($"Playback did not finish within {timeout.TotalSeconds:F0} seconds.");
            if (!ended.Task.Result) throw new InvalidOperationException("Player entered the Error state.");

            long dropped = player.VideoDroppedFrames;
            long finalizeStart = Stopwatch.GetTimestamp();
            await writer.CompleteAsync();
            encodeFinalizeMs = CompositeConstants.TicksToMs(Stopwatch.GetTimestamp() - finalizeStart);
            await writer.DisposeAsync();
            writer = null;
            clock.Stop();
            double wallMs = clock.Elapsed.TotalMilliseconds;
            double throughput = wallMs > 0 ? delivered / (wallMs / 1000.0) : 0;
            peak.Update();
            await player.StopAsync(CancellationToken.None);
            await player.DisposeAsync();
            playerDisposed = true;
            for (int i = 0; i < mainLedger.Count; i++)
                mainLedger[i] = mainLedger[i] with { RefAfterPlayerDispose = mainShareables[i].RefCount };

            string outputDigest = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            if (conversionErrors.Count > 0)
                _bundle.AddLog("warning", "frame-conversion", string.Join("; ", conversionErrors.Take(5)));

            var result = new CompositeRunResult
            {
                WallMs = wallMs,
                ThroughputFps = throughput,
                FramesDelivered = delivered,
                FramesDropped = dropped,
                FramesOutput = framesOutput,
                PeakWorkingSetBytes = peak.WorkingSet,
                PeakManagedHeapBytes = peak.ManagedHeap,
                FrameArrivalMs = arrivals,
                ConvertMs = convertMs,
                GradeMs = gradeMs,
                BlurMs = blurMs,
                VignetteMs = vignetteMs,
                OverlayMs = overlayMs,
                EncodeWriteMs = writeMs,
                EncodeFinalizeMs = encodeFinalizeMs,
                OutputDigest = outputDigest,
                RelativeOutput = outputRelative,
                InputInfo = inputInfo,
                ForegroundInfo = foreground.InputInfo,
                ForegroundDecodeMs = foreground.DecodeMs,
                ForegroundFrames = foreground.Thumbnails.Count,
                ForegroundMatchedFrames = foregroundMatched,
                MaxForegroundPtsDistanceMs = maxForegroundDistanceMs,
                MainCloneLedger = mainLedger,
                ForegroundCloneLedger = foreground.CloneLedger,
                MainCloneFailures = mainCloneFailures,
                ForegroundCloneFailures = foreground.CloneFailures,
            };
            return (result, outputRelative);
        }
        catch
        {
            if (writer is not null) await writer.DisposeAsync();
            digest.Dispose();
            throw;
        }
        finally
        {
            if (!playerDisposed) await player.DisposeAsync();
        }
    }

}
