using System.Diagnostics;
using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Video;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Processes one job: headless decode, colour grade effect and video encode with cancellation support.</summary>
internal sealed class JobProcessor
{
    private readonly ServerOptions _options;
    private readonly IVideoWriterFactory _videoFactory;
    private readonly IMediaPlayerFactory _playerFactory;

    public JobProcessor(ServerOptions options, IVideoWriterFactory videoFactory, IMediaPlayerFactory playerFactory)
    {
        _options = options;
        _videoFactory = videoFactory;
        _playerFactory = playerFactory;
    }

    public async Task<JobProcessResult> ProcessAsync(JobRecord job, CancellationToken ct)
    {
        await using IMediaPlayer player = _playerFactory.Create();
        player.Mode = ProcessingMode.Fastest;
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = ct.Register(() =>
        {
            cancelled.TrySetResult();
            try { _ = player.StopAsync(CancellationToken.None); } catch (ObjectDisposedException) { }
        });
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended.TrySetResult(true);
            else if (e.NewState == MediaState.Error) ended.TrySetResult(false);
        };

        var parameters = new ColorGradeParameters
        {
            Brightness = job.Request.Brightness,
            Contrast = job.Request.Contrast,
            Saturation = job.Request.Saturation,
        };

        long delivered = 0;
        long framesOutput = 0;
        double durationMs = 0;
        byte[] frameBuffer = Array.Empty<byte>();
        IVideoWriter? writer = null;
        var clock = new Stopwatch();
        bool completed = false;

        try
        {
            player.VideoFrameAvailable += frame =>
            {
                long index = delivered++;
                if (!FrameRgbaConverter.TryConvert(frame, frameBuffer, out int width, out int height, out _)) return;
                var image = new RgbaImage(width, height, frameBuffer);
                ColorGradeEffect.ApplyInPlace(image, parameters);
                writer!.WriteFrame(image, frame.Timestamp);
                framesOutput++;
                double fraction = durationMs > 0 ? frame.Timestamp.TotalMilliseconds / durationMs : 0;
                job.ReportProgress(fraction, index + 1);
            };

            clock.Start();
            await player.OpenAsync(new FileMediaSource(job.InputPath), CancellationToken.None);
            TimeSpan duration = player.Duration;
            durationMs = duration.TotalMilliseconds;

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
            frameBuffer = new byte[frameWidth * frameHeight * 4];

            writer = _videoFactory.Create(new VideoWriterRequest
            {
                OutputPath = job.OutputPath,
                Width = frameWidth,
                Height = frameHeight,
                FrameRate = frameRate,
                Container = "mp4",
                VideoCodec = "h264",
                AudioMode = "video-only",
                BitrateKbps = _options.BitrateKbps,
            });

            await player.PlayAsync();
            TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(120, duration.TotalSeconds * 6 + 30));
            Task finished = await Task.WhenAny(ended.Task, cancelled.Task, Task.Delay(timeout));
            if (cancelled.Task.IsCompleted || ct.IsCancellationRequested)
                throw new OperationCanceledException("Job was cancelled.", ct);
            if (finished != ended.Task)
                throw new TimeoutException($"Job did not finish within {timeout.TotalSeconds:F0} seconds.");
            if (!ended.Task.Result)
                throw new InvalidOperationException("Player entered the Error state.");

            long dropped = player.VideoDroppedFrames;
            await writer.CompleteAsync();
            await writer.DisposeAsync();
            writer = null;
            clock.Stop();
            completed = true;
            long bytes = File.Exists(job.OutputPath) ? new FileInfo(job.OutputPath).Length : 0;
            return new JobProcessResult(clock.Elapsed.TotalMilliseconds, delivered, framesOutput, dropped, bytes);
        }
        finally
        {
            if (writer is not null)
            {
                try { await writer.DisposeAsync(); } catch (Exception) { }
            }
            if (!completed)
            {
                try { if (File.Exists(job.OutputPath)) File.Delete(job.OutputPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
