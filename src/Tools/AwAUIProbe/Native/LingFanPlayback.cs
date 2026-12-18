using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.OpenHarmony;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.OHAudio;
using LingFan.Media.Sources;
using LingFan.Media.UI.AwAUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.AwAUIProbe;

/// <summary>
/// 探针播放控制：OpenHarmony 解封装/解码 + OHAudio 真实输出 + Headless 渲染器，
/// 视频帧经 <see cref="AwAuiVideoPresenter"/> 交给 AwAUI 呈现。
/// </summary>
internal static class LingFanPlayback
{
    // 应用沙箱内素材路径：ArkTS 侧启动时把 rawfile 中的 m1.mp4 拷入同目录。
    private const string MediaPath = "/data/storage/el2/base/haps/entry/files/m1.mp4";

    /// <summary>在后台线程启动一次播放（不阻塞 XComponent 初始化线程）。</summary>
    /// <param name="presenter">视频帧呈现器。</param>
    public static void Start(AwAuiVideoPresenter presenter)
    {
        _ = Task.Run(() => RunAsync(presenter));
    }

    private static async Task RunAsync(AwAuiVideoPresenter presenter)
    {
        try
        {
            // ArkTS 侧异步拷贝 rawfile 素材：等素材就绪（最多约 15 秒）
            for (int i = 0; i < 150 && !File.Exists(MediaPath); i++)
                await Task.Delay(100).ConfigureAwait(false);
            if (!File.Exists(MediaPath))
            {
                Console.WriteLine($"[AwAUIProbe] media missing: {MediaPath}");
                return;
            }

            var services = new ServiceCollection();
            services.AddLogging(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
            services.AddLingFanMedia()
                .AddOpenHarmony()
                .AddHeadlessRenderer()
                .AddOHAudioOutput();

            await using var provider = services.BuildServiceProvider();
            var player = provider.GetRequiredService<IMediaPlayer>();
            player.Mode = ProcessingMode.RealTime;

            long convertFailed = 0;
            player.VideoFrameAvailable += frame =>
            {
                if (!presenter.TryPresent(frame))
                    Interlocked.Increment(ref convertFailed);
            };

            await player.OpenAsync(new FileMediaSource(MediaPath)).ConfigureAwait(false);
            Console.WriteLine($"[AwAUIProbe] opened duration={player.Duration} state={player.State}");
            await player.PlayAsync().ConfigureAwait(false);

            // 实时播放：等自然结束或错误（最多约 120 秒）
            for (int i = 0; i < 480; i++)
            {
                var state = player.State;
                if (state is MediaState.Ended or MediaState.Error)
                    break;
                await Task.Delay(250).ConfigureAwait(false);
            }

            Console.WriteLine(
                $"[AwAUIProbe] finished state={player.State} presented={presenter.PresentedFrames} convertFailed={Interlocked.Read(ref convertFailed)}");
            await player.StopAsync().ConfigureAwait(false);
            await player.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AwAUIProbe] playback failed: {ex}");
        }
    }
}
