using System.Diagnostics;
using System.Security.Cryptography;
using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.Video;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.Effects.Hard;

/// <summary>Executes one interpolation run: holds consecutive frames across callbacks, emits midpoints at double rate.</summary>
internal sealed partial class HardRunExecutor
{
    private readonly HardOptions _options;
    private readonly RunBundle _bundle;
    private readonly string _inputPath;
    private readonly string _inputSha256;
    private readonly string? _repoRoot;
    private readonly List<ContactTile> _tiles;
    private byte[] _prevBuffer = Array.Empty<byte>();
    private byte[] _currentBuffer = Array.Empty<byte>();
    private RgbaImage? _midImage;

    public HardRunExecutor(HardOptions options, RunBundle bundle, string inputPath, string inputSha256, string? repoRoot, List<ContactTile> tiles)
    {
        (_options, _bundle, _inputPath, _inputSha256, _repoRoot, _tiles) = (options, bundle, inputPath, inputSha256, repoRoot, tiles);
    }

    public async Task<(HardRunResult Result, string RelativeOutput)> RunOnceAsync(
        IMediaPlayerFactory playerFactory, IVideoWriterFactory videoFactory, bool capture, string outputStem)
    {
        var clock = Stopwatch.StartNew();
        IMediaPlayer player = playerFactory.Create();
        player.Mode = ProcessingMode.Fastest;
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended.TrySetResult(true);
            else if (e.NewState == MediaState.Error) ended.TrySetResult(false);
        };

        long delivered = 0;
        long framesOutput = 0;
        long interpolatedFrames = 0;
        double lastArrivalMs = -1;
        var arrivals = new List<double>();
        var convertMs = new List<double>();
        var estimateMs = new List<double>();
        var interpolateMs = new List<double>();
        var writeMs = new List<double>();
        var conversionErrors = new List<string>();
        var ledger = new List<CloneLedgerEntry>();
        var shareables = new List<IShareableFrameResource>();
        int cloneFailures = 0;
        var peak = new PeakTracker();
        var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        FrameSampler? sampler = null;
        IVideoWriter? writer = null;
        bool captureRun = capture && _options.SampleFrames > 0;
        string outputRelative = "";
        double encodeFinalizeMs = 0;
        double outputFrameRate = 0;
        InputInfo? inputInfo = null;
        int frameWidth = 0;
        int frameHeight = 0;
        TimeSpan prevPts = TimeSpan.Zero;
        TimeSpan lastInterval = TimeSpan.Zero;
        VideoFrame? prevClone = null;
        IShareableFrameResource? prevShareable = null;
        int prevLedgerSlot = -1;
        int pendingMidIndex = -1;
        string pendingMidReason = "";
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
                    cloneFailures++;
                    return;
                }
                int ledgerSlot = ledger.Count;
                ledger.Add(new CloneLedgerEntry((int)index, frame.Timestamp.TotalMilliseconds, shareable.RefCount, 0, 0));
                shareables.Add(shareable);
                bool keepClone = false;
                try
                {
                    long t0 = Stopwatch.GetTimestamp();
                    if (!FrameRgbaConverter.TryConvert(clone, _currentBuffer, out int width, out int height, out string? convertError))
                    {
                        conversionErrors.Add($"frame {index}: {convertError}");
                        return;
                    }
                    convertMs.Add(HardConstants.TicksToMs(Stopwatch.GetTimestamp() - t0));
                    var currentImage = new RgbaImage(width, height, _currentBuffer);
                    bool sampled = false;
                    string reason = "";
                    if (captureRun && sampler is not null) sampled = sampler.ShouldCapture(frame, out reason);

                    if (index == 0)
                    {
                        HardOutput.Write(writer!, currentImage, frame.Timestamp, digest, writeMs, ref framesOutput);
                    }
                    else
                    {
                        var prevImage = new RgbaImage(width, height, _prevBuffer);
                        long e0 = Stopwatch.GetTimestamp();
                        MotionField field = BlockMotionEstimator.Estimate(prevImage, currentImage, _options.FlowScale, _options.FlowBlock, _options.FlowSearch);
                        long e1 = Stopwatch.GetTimestamp();
                        estimateMs.Add(HardConstants.TicksToMs(e1 - e0));
                        MotionInterpolator.InterpolateMidpoint(prevImage, currentImage, _midImage!, field);
                        long e2 = Stopwatch.GetTimestamp();
                        interpolateMs.Add(HardConstants.TicksToMs(e2 - e1));
                        interpolatedFrames++;

                        TimeSpan interval = frame.Timestamp - prevPts;
                        if (interval <= TimeSpan.Zero) interval = lastInterval > TimeSpan.Zero ? lastInterval : TimeSpan.FromSeconds(1.0 / 30.0);
                        lastInterval = interval;
                        TimeSpan midTs = prevPts + TimeSpan.FromTicks(interval.Ticks / 2);
                        HardOutput.Write(writer!, _midImage!, midTs, digest, writeMs, ref framesOutput);
                        if (pendingMidIndex == (int)index - 1)
                        {
                            _bundle.WriteSampleFrame((int)(2 * (index - 1) + 1), midTs, TimeSpan.FromTicks(interval.Ticks / 2), pendingMidReason, _midImage!, "interpolated");
                            _tiles.Add(new ContactTile(ImageOps.DownscaleBox(_midImage!, 320), $"#{(index - 1):D4}->#{index:D4} MID {midTs:hh\\:mm\\:ss\\.fff}"));
                            pendingMidIndex = -1;
                        }
                        HardOutput.Write(writer!, currentImage, frame.Timestamp, digest, writeMs, ref framesOutput);

                        prevClone!.Dispose();
                        int afterRelease = prevShareable!.RefCount;
                        ledger[prevLedgerSlot] = ledger[prevLedgerSlot] with { RefAfterRelease = afterRelease };
                        prevClone = null;
                        prevShareable = null;
                        (_prevBuffer, _currentBuffer) = (_currentBuffer, _prevBuffer);
                    }

                    if (sampled)
                    {
                        _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, currentImage, "input");
                        _tiles.Add(new ContactTile(ImageOps.DownscaleBox(currentImage, 320), $"#{index:D4} IN  {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                        pendingMidIndex = (int)index;
                        pendingMidReason = reason;
                    }

                    prevClone = clone;
                    prevShareable = shareable;
                    prevLedgerSlot = ledgerSlot;
                    prevPts = frame.Timestamp;
                    keepClone = true;
                }
                finally
                {
                    if (!keepClone) clone.Dispose();
                }
            };

            await player.OpenAsync(new FileMediaSource(_inputPath), CancellationToken.None);
            TimeSpan duration = player.Duration;
            if (captureRun) sampler = new FrameSampler(duration, _options.SampleFrames);

            IMediaSession? session = player.Session;
            MediaTrack? track = session?.VideoTracks.FirstOrDefault();
            VideoTrackInfo? info = track?.VideoInfo;
            frameWidth = info?.Width ?? 0;
            frameHeight = info?.Height ?? 0;
            double inputFrameRate = info?.FrameRate ?? 0;
            if (frameWidth <= 0 || frameHeight <= 0) throw new InvalidOperationException("Video track dimensions are unavailable.");
            if ((frameWidth & 1) != 0 || (frameHeight & 1) != 0)
                throw new NotSupportedException($"Even frame dimensions are required; got {frameWidth}x{frameHeight}.");
            if (inputFrameRate <= 0) inputFrameRate = 30;
            outputFrameRate = inputFrameRate * HardConstants.OutputRateMultiplier;
            int bufferSize = frameWidth * frameHeight * 4;
            _prevBuffer = new byte[bufferSize];
            _currentBuffer = new byte[bufferSize];
            _midImage = new RgbaImage(frameWidth, frameHeight, new byte[bufferSize]);
            inputInfo = new InputInfo
            {
                Path = RelativeInputPath(),
                Sha256 = _inputSha256,
                Container = session?.Metadata?.ContainerFormat.ToString(),
                VideoCodec = track?.VideoCodec?.ToString(),
                Width = frameWidth,
                Height = frameHeight,
                FrameRate = inputFrameRate,
                DurationMs = duration.TotalMilliseconds,
            };

            string extension = _options.Container == "webm" ? ".webm" : ".mp4";
            outputRelative = "output/" + outputStem + extension;
            writer = videoFactory.Create(new VideoWriterRequest
            {
                OutputPath = Path.Combine(_bundle.OutputDirectory, outputStem + extension),
                Width = frameWidth,
                Height = frameHeight,
                FrameRate = outputFrameRate,
                Container = _options.Container,
                VideoCodec = _options.VideoCodec,
                AudioMode = _options.AudioMode,
                AudioSourcePath = _inputPath,
                BitrateKbps = _options.BitrateKbps,
            });

            await player.PlayAsync();
            TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(300, duration.TotalSeconds * 20 + 120));
            Task completed = await Task.WhenAny(ended.Task, Task.Delay(timeout));
            if (completed != ended.Task)
                throw new TimeoutException($"Playback did not finish within {timeout.TotalSeconds:F0} seconds.");
            if (!ended.Task.Result) throw new InvalidOperationException("Player entered the Error state.");

            long dropped = player.VideoDroppedFrames;
            if (delivered > 0)
            {
                var lastImage = new RgbaImage(frameWidth, frameHeight, _prevBuffer);
                TimeSpan tailInterval = lastInterval > TimeSpan.Zero ? lastInterval : TimeSpan.FromSeconds(1.0 / 30.0);
                TimeSpan lastTs = prevPts + tailInterval;
                HardOutput.Write(writer, lastImage, lastTs, digest, writeMs, ref framesOutput);
                if (pendingMidIndex == (int)delivered - 1)
                {
                    _bundle.WriteSampleFrame((int)(2 * (delivered - 1)), lastTs, tailInterval, pendingMidReason, lastImage, "output");
                    _tiles.Add(new ContactTile(ImageOps.DownscaleBox(lastImage, 320), $"#{delivered - 1:D4} LAST {lastTs:hh\\:mm\\:ss\\.fff}"));
                }
            }
            if (prevClone is not null)
            {
                prevClone.Dispose();
                ledger[prevLedgerSlot] = ledger[prevLedgerSlot] with { RefAfterRelease = prevShareable!.RefCount };
                prevClone = null;
                prevShareable = null;
            }

            long finalizeStart = Stopwatch.GetTimestamp();
            await writer.CompleteAsync();
            encodeFinalizeMs = HardConstants.TicksToMs(Stopwatch.GetTimestamp() - finalizeStart);
            await writer.DisposeAsync();
            writer = null;
            clock.Stop();
            double wallMs = clock.Elapsed.TotalMilliseconds;
            double throughput = wallMs > 0 ? delivered / (wallMs / 1000.0) : 0;
            double outputThroughput = wallMs > 0 ? framesOutput / (wallMs / 1000.0) : 0;
            peak.Update();
            await player.StopAsync(CancellationToken.None);
            await player.DisposeAsync();
            playerDisposed = true;
            for (int i = 0; i < ledger.Count; i++)
                ledger[i] = ledger[i] with { RefAfterPlayerDispose = shareables[i].RefCount };

            string outputDigest = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            if (conversionErrors.Count > 0)
                _bundle.AddLog("warning", "frame-conversion", string.Join("; ", conversionErrors.Take(5)));

            var result = new HardRunResult
            {
                WallMs = wallMs,
                ThroughputFps = throughput,
                OutputThroughputFps = outputThroughput,
                FramesDelivered = delivered,
                FramesDropped = dropped,
                FramesOutput = framesOutput,
                InterpolatedFrames = interpolatedFrames,
                PeakWorkingSetBytes = peak.WorkingSet,
                PeakManagedHeapBytes = peak.ManagedHeap,
                OutputFrameRate = outputFrameRate,
                FrameArrivalMs = arrivals,
                ConvertMs = convertMs,
                EstimateMs = estimateMs,
                InterpolateMs = interpolateMs,
                EncodeWriteMs = writeMs,
                EncodeFinalizeMs = encodeFinalizeMs,
                OutputDigest = outputDigest,
                RelativeOutput = outputRelative,
                InputInfo = inputInfo,
                CloneLedger = ledger,
                CloneFailures = cloneFailures,
            };
            return (result, outputRelative);
        }
        catch
        {
            prevClone?.Dispose();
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
