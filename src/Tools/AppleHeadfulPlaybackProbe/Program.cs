using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.Apple;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.CoreAudio;
using LingFan.Media.Renderers.Metal;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ProbeShared;

namespace AppleHeadfulPlaybackProbe;

/// <summary>
/// Apple（macOS）有头播放探针：Apple 后端解码 + Metal 渲染器经 CAMetalLayer 上屏（NSWindow 内容视图），
/// 可选 CoreAudio 真实出声。用于验证 <see cref="MetalRenderer.Present"/> 路径（无头探针只覆盖读回）。
/// </summary>
/// <remarks>
/// <para>用法：<c>dotnet AppleHeadfulPlaybackProbe.dll --file &lt;路径&gt; [--duration 秒] [--no-hw] [--silent] [--window-w 宽] [--window-h 高]</c></para>
/// <para>线程模型：AppKit 事件泵独占 OS 主线程（nextEventMatchingMask 要求主线程），播放操作在任务线程异步执行；
/// 主线程在播放任务完成前持续泵事件。帧的 Present 由管线线程调用，Metal 命令队列与 CAMetalLayer 支持跨线程提交。
/// AppKit 仅创建 NSWindow 与内容视图，渲染器 Attach 自建 CAMetalLayer。</para>
/// </remarks>
internal static partial class Program
{
    [SupportedOSPlatform("macos")]
    private static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Console.WriteLine("本探针仅适用于 macOS。");
            return 3;
        }

        string? file = ParseOption(args, "--file") ?? FindDefaultMedia();
        if (file is null || !File.Exists(file))
        {
            Console.Error.WriteLine($"找不到媒体文件：{file ?? "(null)"}");
            return 2;
        }

        double duration = ParseDouble(args, "--duration", 10);
        int winW = (int)ParseDouble(args, "--window-w", 960);
        int winH = (int)ParseDouble(args, "--window-h", 540);
        bool noHw = HasFlag(args, "--no-hw") || HasFlag(args, "--force-sw");
        bool silent = HasFlag(args, "--silent");
        bool verbose = HasFlag(args, "--verbose");
        bool noZeroCopy = HasFlag(args, "--no-zc");
        int saveEvery = (int)ParseDouble(args, "--save-every", 0);
        string saveDir = ParseOption(args, "--save-dir") ?? Path.Combine(Path.GetTempPath(), "apple-headful-frames");

        if (noHw)
            Environment.SetEnvironmentVariable("LINGFAN_APPLE_VT_FORCE_SW", "1");

        Console.WriteLine("=== LingFan.Media Apple 有头播放探针（NSWindow + CAMetalLayer + MetalRenderer）===");
        Console.WriteLine($"素材={file} 观察={duration}s 窗口={winW}x{winH} 硬解={(noHw ? "强制软解" : "默认")} 音频={(silent ? "静音(NoOp)" : "CoreAudio 真实输出")} 零拷贝={!noZeroCopy}");

        var host = AppKitHost.Create(winW, winH, "LingFan Apple Headful");
        try
        {
            var (sp, player, countingFactory) = BuildPlayer(noZeroCopy, silent, verbose, saveEvery, saveDir);
            await using var _sp = sp;

            var stats = new PlaybackStats();
            player.AudioDataAvailable += f =>
            {
                Interlocked.Increment(ref stats.AudioCallbacks);
                Interlocked.Add(ref stats.AudioSamples, f.FrameCount);
                if (stats.SampleRate == 0) stats.SampleRate = f.SampleRate;
            };

            // 播放操作放在任务线程异步执行；OS 主线程专用于 AppKit 事件泵。
            var playbackTask = Task.Run(() => RunPlaybackAsync(player, host, countingFactory, file!, duration, stats, verbose));

            // OS 主线程泵事件，直到播放任务完成。
            while (!playbackTask.IsCompleted)
            {
                host.PumpOnce();
                Thread.Sleep(8);
            }
            int rc = playbackTask.GetAwaiter().GetResult();
            return rc;
        }
        finally
        {
            host.Dispose();
        }
    }

    [SupportedOSPlatform("macos")]
    private static async Task<int> RunPlaybackAsync(IMediaPlayer player, AppKitHost host,
        CountingVideoRendererFactory countingFactory, string file, double duration, PlaybackStats stats, bool verbose)
    {
        try
        {
            Console.WriteLine($"OpenAsync: {file}");
            await player.OpenAsync(new FileMediaSource(file), CancellationToken.None);
            Console.WriteLine($"  OpenAsync 完成 Duration={player.Duration:g} 状态={player.State} " +
                $"视频轨={player.Session?.VideoTracks.Count ?? 0} 音频轨={player.Session?.AudioTracks.Count ?? 0}");

            var renderer = countingFactory.Last;
            if (renderer is null)
            {
                Console.WriteLine("[HEADFUL-VIDEO] FAIL：未创建 Metal 渲染器实例。");
                return 1;
            }
            renderer.Attach(new NsViewRenderTarget(host.View, host.PixelWidth, host.PixelHeight, host.Scale));
            player.VideoFrameAvailable += f => renderer.Present(f);
            Console.WriteLine($"[HEADFUL-ATTACH] view=0x{host.View:X} 像素={host.PixelWidth}x{host.PixelHeight} 已附加 MetalRenderer");

            await player.PlayAsync();
            Console.WriteLine("[HEADFUL] PlayAsync 返回，等待播放结束…");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            double cap = player.Duration.TotalSeconds > 0 ? player.Duration.TotalSeconds + 5 : duration;
            if (duration > 0) cap = Math.Min(cap, duration);
            var endAt = sw.Elapsed.TotalSeconds + cap;
            while (sw.Elapsed.TotalSeconds < endAt)
            {
                await Task.Delay(200);
                if (player.State is MediaState.Ended or MediaState.Error) break;
            }

            int presentCount = renderer.PresentCount;
            Console.WriteLine($"[HEADFUL] 播放结束 state={player.State} pos={player.Position:g} Duration={player.Duration:g} " +
                $"present={presentCount} dropped={player.VideoDroppedFrames} " +
                $"audioCallbacks={stats.AudioCallbacks} audioSamples={stats.AudioSamples} sampleRate={stats.SampleRate}");
            Console.WriteLine($"[HEADFUL-VIDEO] present={presentCount} => {(presentCount >= 5 ? "PASS" : "FAIL")}");

            await player.StopAsync();
            return presentCount >= 5 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] {ex.GetType().Name}: {ex.Message}");
            if (verbose) Console.WriteLine(ex.StackTrace);
            return 1;
        }
        finally
        {
            try { await player.DisposeAsync(); } catch { }
        }
    }

    /// <summary>播放期间的音频回调观测量（任务线程与原线程经 Interlocked 共享）。</summary>
    private sealed class PlaybackStats
    {
        public long AudioCallbacks;
        public long AudioSamples;
        public int SampleRate;
    }

    [SupportedOSPlatform("macos")]
    private static (ServiceProvider Sp, IMediaPlayer Player, CountingVideoRendererFactory Counting) BuildPlayer(
        bool noZeroCopy, bool silent, bool verbose, int saveEvery, string saveDir)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b
            .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "[HH:mm:ss.fff] "; })
            .SetMinimumLevel(verbose ? LogLevel.Debug : LogLevel.Information));

        var builder = services.AddLingFanMedia()
            .AddApple(o => o.EnableVideoToolboxZeroCopy = !noZeroCopy)
            .AddMetalRenderer();
        if (silent)
            builder.AddSilentAudioOutput();
        else
            builder.AddCoreAudioOutput();

        // 保留 AddMetalRenderer 注册的 MetalGpuFrameProducer（零拷贝设备上下文/生产者），
        // 仅把 IVideoRendererFactory 的解析改为包装了真实 MetalRendererFactory 单例的计数装饰器。
        builder.Services.AddSingleton(sp => new CountingVideoRendererFactory(
            sp.GetRequiredService<MetalRendererFactory>(), saveEvery, saveDir));
        builder.Services.AddSingleton<IVideoRendererFactory>(sp => sp.GetRequiredService<CountingVideoRendererFactory>());

        var sp = services.BuildServiceProvider();
        var player = sp.GetRequiredService<IMediaPlayer>();
        var counting = sp.GetRequiredService<CountingVideoRendererFactory>();
        return (sp, player, counting);
    }
}
