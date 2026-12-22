using LingFan.Media.Abstractions;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.DeterministicFrames;

/// <summary>Verifies that seek followed by forward decoding reaches the same frame as sequential decoding.</summary>
internal static class SeekVerifier
{
    public static async Task<SeekCheck> VerifyAsync(IMediaPlayerFactory factory, string inputPath, double targetMs, PassResult sequential)
    {
        await using IMediaPlayer player = factory.Create();
        player.Mode = ProcessingMode.Fastest;
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFrame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var found = new TaskCompletionSource<(double PtsMs, string Hash)>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool seekReturned = false;
        player.StateChanged += (_, e) =>
        {
            if (e.NewState == MediaState.Ended) ended.TrySetResult(true);
            else if (e.NewState == MediaState.Error) ended.TrySetResult(false);
        };
        player.VideoFrameAvailable += frame =>
        {
            firstFrame.TrySetResult();
            if (!seekReturned || found.Task.IsCompleted) return;
            if (frame.Timestamp.TotalMilliseconds + 0.001 < targetMs) return;
            if (FrameHash.TryCompute(frame, out string hash, out _))
                found.TrySetResult((frame.Timestamp.TotalMilliseconds, hash));
        };

        await player.OpenAsync(new FileMediaSource(inputPath), CancellationToken.None);
        await player.PlayAsync();
        await Task.WhenAny(firstFrame.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        await player.SeekAsync(TimeSpan.FromMilliseconds(targetMs), CancellationToken.None);
        seekReturned = true;
        await Task.WhenAny(found.Task, ended.Task, Task.Delay(TimeSpan.FromSeconds(30)));
        double foundPts = double.NaN;
        string foundHash = "";
        if (found.Task.IsCompletedSuccessfully)
        {
            (foundPts, foundHash) = found.Task.Result;
        }
        await player.StopAsync(CancellationToken.None);

        FrameMetadata? match = double.IsNaN(foundPts)
            ? null
            : sequential.Frames.FirstOrDefault(frame => Math.Abs(frame.PtsMs - foundPts) <= 0.05);
        bool matched = match is not null && match.Hash.Length > 0 && match.Hash == foundHash;
        return new SeekCheck(targetMs, foundPts, match?.Index ?? -1, matched, foundHash, match?.Hash ?? "");
    }
}
