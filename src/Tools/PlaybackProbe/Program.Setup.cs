using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Backends.MediaFoundation;
using LingFan.Media.Backends.VLCNative;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.Wasapi;
using LingFan.Media.Renderers.Vulkan;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace PlaybackProbe;

/// <summary>
/// DI 装配与启动配置打印。
/// </summary>
/// <remarks>
/// <para>装配顺序即回退优先级，因此它必须是一段可以整体阅读的代码，不分散到各分支里。
/// 单路装配的「摘除另一路工厂」必须发生在 <c>BuildServiceProvider</c> 之前——
/// 容器构建后描述符集合即被固化，再改不生效。</para>
/// </remarks>
internal static partial class Program
{
    private static ServiceProvider BuildServices(ProbeOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b
            .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "[HH:mm:ss.fff] "; })
            .SetMinimumLevel(options.Verbose ? LogLevel.Debug : LogLevel.Information));

        //  开箱即用：注册多个后端（顺序=回退优先级）+ 一个渲染器 + 一个输出。
        // 之后 GetRequiredService<IMediaPlayer>() 拿到的就是「回退中间件」，完全不知道后端。
        // 顺序 MF -> FFmpeg -> VLC：264/MP4 由 MF 命中，WebM/HEVC 由 MF 失败再回退 ffmpeg。
        var builder = services.AddLingFanMedia()
            .AddMediaFoundation(o => { if (options.NoFusion) o.EnableReaderDecodeFusion = false; })
            .AddFFmpeg()
            .AddVLCNative();
        if (!options.AudioOnly) { if (options.UseGpu) builder.AddVulkanRenderer(); else builder.AddHeadlessRenderer(); }
        if (!options.VideoOnly) { if (options.UseSound) builder.AddWasapiOutput(); else builder.AddSilentAudioOutput(); }

        // 单路装配：注册后摘除另一路的全部解码工厂（AddXxx 把解封装+视频+音频捆绑注册，
        // 而解封装工厂必须保留——纯音频也需要容器解封装）。必须在 BuildServiceProvider
        // 之前过滤 ServiceDescriptor——容器构建后描述符集合即被固化。
        if (options.VideoOnly || options.AudioOnly)
        {
            var dropType = options.VideoOnly ? typeof(IAudioDecoderFactory) : typeof(IVideoDecoderFactory);
            for (int i = services.Count - 1; i >= 0; i--)
                if (services[i].ServiceType == dropType)
                    services.RemoveAt(i);
        }

        return services.BuildServiceProvider();
    }

    private static void PrintRunConfiguration(ProbeOptions options)
    {
        Console.WriteLine($"媒体文件 : {options.File}");
        Console.WriteLine($"渲染器   : {(options.UseGpu ? "D3D11（有头路径，需 UI Present Sink 才实际上屏）" : "NoOp 无头（视频帧经事件输出）")}");
        Console.WriteLine($"音频输出 : {(options.UseSound ? "WASAPI 真实出声" : "静音（仅数据输出）")}");
        if (options.NoFusion)
            Console.WriteLine("MF 诊断   : --no-fusion 已开启 → 关闭 SourceReader 解码一体，强制 MFVideoDecoder 自管 MFT（零拷贝定界对照）");
        if (options.VideoOnly)
            Console.WriteLine("单路装配  : --video-only → 不注册任何音频解码/输出后端（无声画面；容器音轨即使存在也不装配）");
        if (options.AudioOnly)
            Console.WriteLine("单路装配  : --audio-only → 不注册任何视频解码/渲染后端（纯音频；容器视轨即使存在也不装配）");
    }
}
