using LingFan.Media.Abstractions;
using LingFan.Media.Samples.Metrics;
using LingFan.Media.Sources;

namespace LingFan.Media.Samples.Effects.Simple;

// Verification helpers kept apart from the frame pipeline so the hot path stays readable.
internal sealed partial class EffectRunExecutor
{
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
