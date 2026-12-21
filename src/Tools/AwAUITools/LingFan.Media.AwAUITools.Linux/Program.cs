using AwAUI.Desktop;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Platforms.Linux;
using LingFan.Media.GPUShare.Vulkan;
using LingFan.Media.Renderers.Vulkan;
using LingFan.Media.UI.AwAUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// AwAUI Linux 演示入口：装配 FFmpeg VAAPI、LingFan Vulkan 共享表面、AwAUI Vulkan 视频渲染器与桌面宿主。
/// </summary>
public static class Program
{
    /// <summary>进程入口。</summary>
    /// <param name="args">命令行参数，见 <see cref="ProbeOptions"/>。</param>
    /// <returns>进程退出码。</returns>
    [STAThread]
    public static int Main(string[] args)
    {
        ProbeOptions options;
        try
        {
            options = ProbeOptions.Parse(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AwAUITools] 参数错误：{ex.Message}");
            return 2;
        }

        using ServiceProvider provider = BuildServices(options).BuildServiceProvider();
        ConfigureRenderers(provider, options);

        ILoggerFactory loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        IMediaPlayer player = provider.GetRequiredService<IMediaPlayer>();
        var session = new ProbeSession(
            options, player, loggerFactory.CreateLogger<ProbeSession>());
        ILogger hostLogger = loggerFactory.CreateLogger("AwAUI");

        return AwAppBuilder.Create()
            .UseGpuRenderer(options.GpuRenderer)
            .ConfigureHost((host, context) =>
            {
                ProbeRuntime.Host = host;
                ProbeRuntime.RendererName = context.Renderer.Name;
                hostLogger.LogInformation(
                    "[AWAUI-HOST] renderer={Renderer} capabilities={Capabilities}",
                    context.Renderer.Name, context.Renderer.Capabilities);
                context.Renderer.Degraded += message =>
                {
                    Interlocked.Increment(ref ProbeRuntime.DegradedCount);
                    hostLogger.LogWarning("[AWAUI-DEGRADED] {Message}", message);
                };
            })
            .RunApplication(new ProbeApp(provider, options, session), args);
    }

    private static void ConfigureRenderers(ServiceProvider provider, ProbeOptions options)
    {
        if (!options.GpuRenderer)
            return;

        string? configured = Environment.GetEnvironmentVariable("AWAUI_RENDERER");
        if (string.IsNullOrWhiteSpace(configured))
        {
            // Linux 桌面包默认 GLES；Vulkan 共享表面互操作要求 AwAUI 使用 Vulkan 后端。
            Environment.SetEnvironmentVariable("AWAUI_RENDERER", "vulkan");
        }
        else if (string.Equals(configured.Trim(), "software", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            VulkanRendererFactory vk = provider.GetRequiredService<VulkanRendererFactory>();
            string? adapterSpec = Environment.GetEnvironmentVariable("LINGFAN_VULKAN_ADAPTER");
            if (!string.IsNullOrWhiteSpace(adapterSpec))
            {
                try
                {
                    vk.PreferredAdapter = VulkanAdapterPreference.Parse(adapterSpec);
                }
                catch (FormatException ex)
                {
                    Console.Error.WriteLine($"[AwAUITools] LINGFAN_VULKAN_ADAPTER 格式无效，使用默认选卡：{ex.Message}");
                }
            }
            _ = vk.Context;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AwAUITools] 配置 Vulkan 渲染器失败，继续启动：{ex.Message}");
        }
    }

    private static IServiceCollection BuildServices(ProbeOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder
            .AddSimpleConsole(console => console.SingleLine = true)
            .SetMinimumLevel(LogLevel.Information));

        MediaBuilder media = services.AddLingFanMedia();
        media.AddFFmpeg(ffmpeg =>
        {
            ffmpeg.FFmpegLibraryPath = AppContext.BaseDirectory;
            ffmpeg.LogLevel = 16; // AV_LOG_ERROR：探针只关心错误，避免原生日志刷屏。
            ffmpeg.HardwareAcceleration = options.HardwareAcceleration;
        });

        // AddVulkanRenderer() 提供共享 Vulkan 设备与帧生产者；随后把 AwAUI 视频渲染器工厂注册为
        // 最后一个 IVideoRendererFactory，播放器与 VideoView 都选中这条通道。
        media.AddVulkanRenderer();
        services.AddVaApi();
        media.AddAwAuiVideoRenderer();
        media.AddSilentAudioOutput();
        return services;
    }
}
