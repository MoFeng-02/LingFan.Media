using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Decodes a downloaded job result, samples frames into the run bundle and reports the decoded frame count.</summary>
internal static class ResultFrameSampler
{
    public static async Task<long> SampleAsync(IMediaPlayerFactory playerFactory, string videoPath, RunBundle bundle, int sampleCount, List<ContactTile> tiles, string variantLabel)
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
        FrameSampler? sampler = null;
        byte[] frameBuffer = Array.Empty<byte>();
        player.VideoFrameAvailable += frame =>
        {
            long index = delivered++;
            if (sampler is null || !sampler.ShouldCapture(frame, out string reason)) return;
            if (!FrameRgbaConverter.TryConvert(frame, frameBuffer, out int width, out int height, out string? error))
            {
                bundle.AddLog("warning", "result-sampling", $"frame {index}: {error}");
                return;
            }
            var image = new RgbaImage(width, height, frameBuffer);
            bundle.WriteSampleFrame((int)index, frame.Timestamp, frame.Duration, reason, image, variantLabel);
            tiles.Add(new ContactTile(ImageOps.DownscaleBox(image, 320), $"#{index:D4} {frame.Timestamp:hh\\:mm\\:ss\\.fff} {reason.ToUpperInvariant()}"));
        };

        await player.OpenAsync(new FileMediaSource(videoPath), CancellationToken.None);
        if (sampleCount > 0) sampler = new FrameSampler(player.Duration, sampleCount);
        VideoTrackInfo? info = player.Session?.VideoTracks.FirstOrDefault()?.VideoInfo;
        if (info is not null && info.Width > 0 && info.Height > 0)
            frameBuffer = new byte[info.Width * info.Height * 4];

        await player.PlayAsync();
        Task completed = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(120)));
        if (completed != ended.Task || !ended.Task.Result)
            throw new InvalidOperationException($"Result verification decode failed for {Path.GetFileName(videoPath)}.");
        await player.StopAsync(CancellationToken.None);
        return delivered;
    }
}
