using System.Diagnostics;
using System.Security.Cryptography;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.D3D11;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Samples.Video;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Executes one decode-effect-encode run and collects stage timings and sampled frames.</summary>
internal sealed partial class EffectRunExecutor
{
    private readonly EffectSimpleOptions _options;
    private readonly RunBundle _bundle;
    private readonly string _inputPath;
    private readonly string _inputSha256;
    private readonly string? _repoRoot;
    private readonly ColorGradeParameters _parameters;
    private readonly List<ContactTile> _tiles;
    private readonly D3D11GpuFrameProcessor? _processor;
    private bool UseGpu => _options.Accel == "gpu";
    private byte[] _frameBuffer = Array.Empty<byte>();
    private byte[] _identityBuffer = Array.Empty<byte>();
    private byte[] _parityBuffer = Array.Empty<byte>();
    private byte[] _gpuParameters = Array.Empty<byte>();
    private byte[] _gpuIdentityParameters = Array.Empty<byte>();
    private IGpuTextureResource? _gpuOutput;
    private IGpuTextureResource? _gpuIdentityOutput;
    private int _frameWidth;
    private int _frameHeight;
    private string? _gpuSetupError;
    public EffectRunExecutor(EffectSimpleOptions options, RunBundle bundle, string inputPath, string inputSha256, string? repoRoot, ColorGradeParameters parameters, List<ContactTile> tiles, D3D11GpuFrameProcessor? processor = null)
    {
        (_options, _bundle, _inputPath, _inputSha256, _repoRoot, _parameters, _tiles, _processor) = (options, bundle, inputPath, inputSha256, repoRoot, parameters, tiles, processor);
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
        var gpuMs = new List<double>();
        var gpuSubmitMs = new List<double>();
        var gpuReadbackMs = new List<double>();
        var fallbackReasons = new List<string>();
        var conversionErrors = new List<string>();
        int gpuFrames = 0;
        int cpuFrames = 0;
        int parityFrames = 0;
        long paritySamples = 0;
        long paritySum = 0;
        int parityMax = 0;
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

                bool sampled = false;
                string reason = "";
                if (captureRun && sampler is not null && sampler.ShouldCapture(frame, out reason)) sampled = true;

                RgbaImage? image = null;
                bool gpuUsed = false;
                if (UseGpu && _processor is not null && _gpuOutput is not null && frame.Resource is IGpuTextureResource gpu)
                {
                    long g0 = Stopwatch.GetTimestamp();
                    bool submitted = _processor.TryProcess(gpu, _gpuParameters, _gpuOutput, out string? gpuError);
                    long g1 = Stopwatch.GetTimestamp();
                    string? readError = null;
                    if (submitted && _processor.TryReadbackRgba(_gpuOutput, _frameBuffer, _frameWidth, _frameHeight, out readError))
                    {
                        long g2 = Stopwatch.GetTimestamp();
                        gpuSubmitMs.Add(EffectSimpleConstants.TicksToMs(g1 - g0));
                        gpuReadbackMs.Add(EffectSimpleConstants.TicksToMs(g2 - g1));
                        gpuMs.Add(EffectSimpleConstants.TicksToMs(g2 - g0));
                        gpuUsed = true;
                        gpuFrames++;
                        image = new RgbaImage(_frameWidth, _frameHeight, _frameBuffer);
                    }
                    else if (fallbackReasons.Count < 5)
                    {
                        fallbackReasons.Add(!submitted ? "stage: " + (gpuError ?? "GPU stage failed") : "readback: " + (readError ?? "GPU readback failed"));
                    }
                }

                if (image is null)
                {
                    if (UseGpu && !gpuUsed && fallbackReasons.Count < 5)
                    {
                        if (_processor is null) fallbackReasons.Add("GPU stage was not created");
                        else if (_gpuSetupError is not null) fallbackReasons.Add(_gpuSetupError);
                        else if (_gpuOutput is null) fallbackReasons.Add("GPU output texture was not created");
                        else if (frame.Resource is not IGpuTextureResource) fallbackReasons.Add("decoded frame is not a GPU texture resource");
                    }
                    long t0 = Stopwatch.GetTimestamp();
                    if (!FrameRgbaConverter.TryConvert(frame, _frameBuffer, out int width, out int height, out string? convertError))
                    {
                        conversionErrors.Add($"frame {index}: {convertError}");
                        return;
                    }
                    convertMs.Add(EffectSimpleConstants.TicksToMs(Stopwatch.GetTimestamp() - t0));
                    image = new RgbaImage(width, height, _frameBuffer);
                    if (sampled)
                    {
                        _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image, "input");
                        _tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} IN  {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                    }
                    long t2 = Stopwatch.GetTimestamp();
                    ColorGradeEffect.ApplyInPlace(image, _parameters);
                    effectMs.Add(EffectSimpleConstants.TicksToMs(Stopwatch.GetTimestamp() - t2));
                    cpuFrames++;
                }
                else if (sampled)
                {
                    // The identity stage yields the ungraded converted input for the sample and the CPU reference.
                    if (gpuUsed && _processor is not null && _gpuIdentityOutput is not null && frame.Resource is IGpuTextureResource gpuFrame
                        && _processor.TryProcess(gpuFrame, _gpuIdentityParameters, _gpuIdentityOutput, out _)
                        && _processor.TryReadbackRgba(_gpuIdentityOutput, _identityBuffer, _frameWidth, _frameHeight, out _))
                    {
                        var inputImage = new RgbaImage(_frameWidth, _frameHeight, _identityBuffer);
                        _bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, inputImage, "input");
                        _tiles.Add(new ContactTile(ImageOps.DownscaleBox(inputImage, 320), $"#{index:D4} IN  {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
                        Array.Copy(_identityBuffer, _parityBuffer, _identityBuffer.Length);
                        var reference = new RgbaImage(_frameWidth, _frameHeight, _parityBuffer);
                        ColorGradeEffect.ApplyInPlace(reference, _parameters);
                        for (int p = 0; p < reference.Pixels.Length; p += 4)
                        {
                            for (int c = 0; c < 3; c++)
                            {
                                int diff = Math.Abs(reference.Pixels[p + c] - image.Pixels[p + c]);
                                paritySum += diff;
                                paritySamples++;
                                if (diff > parityMax) parityMax = diff;
                            }
                        }
                        parityFrames++;
                    }
                    else
                    {
                        _bundle.AddLog("warning", "gpu-sampling", $"frame {index}: sampled GPU input could not be read back");
                    }
                }

                long t3 = Stopwatch.GetTimestamp();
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
            _frameWidth = frameWidth;
            _frameHeight = frameHeight;
            _frameBuffer = new byte[frameWidth * frameHeight * 4];
            if (UseGpu)
            {
                _identityBuffer = new byte[_frameBuffer.Length];
                _parityBuffer = new byte[_frameBuffer.Length];
                _gpuParameters = ColorGradeGpuStage.PackParameters(frameWidth, frameHeight, _parameters);
                _gpuIdentityParameters = ColorGradeGpuStage.PackParameters(frameWidth, frameHeight, new ColorGradeParameters());
                if (_processor is not null)
                {
                    if (_processor.TryCreateOutput(frameWidth, frameHeight, out _gpuOutput, out string? outputError))
                    {
                        if (!_processor.TryCreateOutput(frameWidth, frameHeight, out _gpuIdentityOutput, out string? identityError))
                            _bundle.AddLog("warning", "gpu-sampling", $"identity output unavailable: {identityError}");
                    }
                    else
                    {
                        _gpuSetupError = outputError ?? "GPU output texture creation failed";
                    }
                }
            }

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
            ParityStats? parity = parityFrames > 0 && paritySamples > 0
                ? new ParityStats(parityFrames, paritySamples, (double)paritySum / paritySamples, parityMax)
                : null;

            var result = new EffectRunResult(wallMs, throughput, delivered, dropped, framesOutput, peak.WorkingSet, peak.ManagedHeap,
                arrivals, convertMs, effectMs, writeMs, encodeFinalizeMs, outputDigest, outputRelative, inputInfo,
                gpuFrames, cpuFrames, gpuMs, gpuSubmitMs, gpuReadbackMs, fallbackReasons, parity);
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
            _gpuOutput?.Dispose();
            _gpuOutput = null;
            _gpuIdentityOutput?.Dispose();
            _gpuIdentityOutput = null;
        }
    }
}
