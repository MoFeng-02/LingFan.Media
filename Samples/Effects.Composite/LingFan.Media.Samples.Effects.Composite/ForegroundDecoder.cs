using System.Diagnostics;
using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Bundle;
using LingFan.Media.Samples.Effects;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Decodes the foreground input into downscaled inset thumbnails and accounts for clone lifetimes.</summary>
internal static class ForegroundDecoder
{
    public static async Task<ForegroundDecodeResult> DecodeAsync(
        IMediaPlayerFactory factory,
        string path,
        string sha256,
        int pipWidth,
        string? repoRoot,
        RunBundle bundle)
    {
        var result = new ForegroundDecodeResult();
        long started = Stopwatch.GetTimestamp();
        IMediaPlayer player = factory.Create();
        player.Mode = ProcessingMode.Fastest;
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended.TrySetResult(true);
            else if (e.NewState == MediaState.Error) ended.TrySetResult(false);
        };

        var pending = new List<(int Index, double PtsMs, int RefAfterClone, int RefAfterRelease)>();
        var pendingShareables = new List<IShareableFrameResource>();
        byte[] frameBuffer = Array.Empty<byte>();
        long delivered = 0;

        player.VideoFrameAvailable += frame =>
        {
            long index = delivered++;
            if (!frame.TryClone(out VideoFrame? clone) || clone is null || clone.Resource is not IShareableFrameResource shareable)
            {
                clone?.Dispose();
                result.CloneFailures++;
                return;
            }
            int refAfterClone = shareable.RefCount;
            try
            {
                if (!FrameRgbaConverter.TryConvert(clone, frameBuffer, out int width, out int height, out string? error))
                    throw new InvalidOperationException($"Foreground frame {index} could not be converted: {error}");
                var image = new RgbaImage(width, height, frameBuffer);
                result.Timestamps.Add(frame.Timestamp);
                result.Thumbnails.Add(OverlayEffect.CreateThumbnail(image, pipWidth));
            }
            finally
            {
                clone.Dispose();
            }
            int refAfterRelease = shareable.RefCount;
            pending.Add(((int)index, frame.Timestamp.TotalMilliseconds, refAfterClone, refAfterRelease));
            pendingShareables.Add(shareable);
        };

        try
        {
            await player.OpenAsync(new FileMediaSource(path), CancellationToken.None);
            TimeSpan duration = player.Duration;
            IMediaSession? session = player.Session;
            MediaTrack? track = session?.VideoTracks.FirstOrDefault();
            VideoTrackInfo? info = track?.VideoInfo;
            int width0 = info?.Width ?? 0;
            int height0 = info?.Height ?? 0;
            if (width0 <= 0 || height0 <= 0) throw new InvalidOperationException("Foreground video track dimensions are unavailable.");
            frameBuffer = new byte[width0 * height0 * 4];
            result.InputInfo = new InputInfo
            {
                Path = RelativePath(path, repoRoot),
                Sha256 = sha256,
                Container = session?.Metadata?.ContainerFormat.ToString(),
                VideoCodec = track?.VideoCodec?.ToString(),
                Width = width0,
                Height = height0,
                FrameRate = info?.FrameRate,
                DurationMs = duration.TotalMilliseconds,
            };

            await player.PlayAsync();
            TimeSpan timeout = TimeSpan.FromSeconds(Math.Max(120, duration.TotalSeconds * 6 + 30));
            Task completed = await Task.WhenAny(ended.Task, Task.Delay(timeout));
            if (completed != ended.Task)
                throw new TimeoutException($"Foreground decode did not finish within {timeout.TotalSeconds:F0} seconds.");
            if (!ended.Task.Result) throw new InvalidOperationException("Foreground player entered the Error state.");
            await player.StopAsync(CancellationToken.None);
        }
        finally
        {
            await player.DisposeAsync();
        }

        for (int i = 0; i < pending.Count; i++)
        {
            var item = pending[i];
            result.CloneLedger.Add(new CloneLedgerEntry(item.Index, item.PtsMs, item.RefAfterClone, item.RefAfterRelease, pendingShareables[i].RefCount));
        }
        result.DecodeMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        if (result.Thumbnails.Count == 0) throw new InvalidOperationException("Foreground input delivered no convertible frames.");
        if (result.CloneFailures > 0)
            bundle.AddLog("warning", "foreground-clone", $"{result.CloneFailures} foreground frames could not be cloned");
        return result;
    }

    private static string RelativePath(string path, string? repoRoot)
    {
        if (repoRoot is not null)
        {
            string root = repoRoot.EndsWith(Path.DirectorySeparatorChar) ? repoRoot : repoRoot + Path.DirectorySeparatorChar;
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Path.GetRelativePath(repoRoot, path).Replace('\\', '/');
        }
        return Path.GetFileName(path);
    }
}
