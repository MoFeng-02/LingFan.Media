// 需要：
//   dotnet add package LingFan.Media.Extensions
//   dotnet add package LingFan.Media.Backends.FFmpeg
//   dotnet add package LingFan.Media.Sources
//   dotnet add package LingFan.Media.Consumers
// FFmpeg 原生库须随应用部署。

using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;

const string inputPath = "path/to/video.mp4";

var services = new ServiceCollection();
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddHeadlessRenderer()
        .AddSilentAudioOutput();

await using ServiceProvider provider = services.BuildServiceProvider();
IMediaPlayerFactory factory = provider.GetRequiredService<IMediaPlayerFactory>();

await using IMediaPlayer player = factory.Create();
player.Mode = ProcessingMode.Fastest;

var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
player.StateChanged += (_, args) =>
{
    if (args.NewState == MediaState.Ended)
        completed.TrySetResult(true);
    else if (args.NewState == MediaState.Error)
        completed.TrySetResult(false);
};

player.ErrorOccurred += (_, args) =>
{
    Console.Error.WriteLine($"{args.ErrorCode}: {args.Message}");
    if (args.IsFatal)
        completed.TrySetException(args.Exception ?? new InvalidOperationException(args.Message));
};

long frameCount = 0;
player.VideoFrameAvailable += frame =>
{
    // 帧是只读借用。不得释放它，也不得保留引用。
    Interlocked.Increment(ref frameCount);

    if (frame.Resource is SoftwareFrameResource cpu)
    {
        // 只在回调内读 cpu.Data、cpu.Format、cpu.Stride。
        // 向调用方自有内存按行拷贝时必须尊重 stride。
        _ = cpu.Data.Length;
    }

    // 回调后还要持有帧，就在这里用 TryClone 或 TryCopy，并释放产出的帧。
    // 两个 API 都可能返回 false。
};

await player.OpenAsync(new FileMediaSource(inputPath), CancellationToken.None);
Console.WriteLine($"Duration: {player.Duration}");

await player.PlayAsync();

Task finished = await Task.WhenAny(completed.Task, Task.Delay(TimeSpan.FromMinutes(2)));
if (finished != completed.Task)
    throw new TimeoutException("The media did not finish before the timeout.");
if (!await completed.Task)
    throw new InvalidOperationException("The player entered the Error state.");

await player.StopAsync(CancellationToken.None);
Console.WriteLine($"Decoded video frames: {frameCount}");
