using AwAUI.Desktop;
using AwAUI.Themes.Fluent;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.Apple;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.CoreAudio;
using LingFan.Media.Renderers.Metal;
using LingFan.Media.UI.AwAUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// AwAUI macOS 演示工具入口：装配 Apple 后端、Metal 共享设备、AwAUI 视频渲染器与桌面宿主。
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

        if (!options.HardwareAcceleration)
            Environment.SetEnvironmentVariable("LINGFAN_APPLE_VT_FORCE_SW", "1");

        using ServiceProvider provider = BuildServices(options).BuildServiceProvider();
        ILoggerFactory loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        IMediaPlayer player = provider.GetRequiredService<IMediaPlayer>();
        var session = new ProbeSession(
            options, player, loggerFactory.CreateLogger<ProbeSession>());
        ILogger hostLogger = loggerFactory.CreateLogger("AwAUI");

        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(options.GpuRenderer)
            .UseDefaultTextEngine()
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
            .ConfigureHost(host => host.UseFluentTheme())
            .RunApplication(new ProbeApp(provider, options, session), args);
    }

    private static IServiceCollection BuildServices(ProbeOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder
            .AddSimpleConsole(console => console.SingleLine = true)
            .SetMinimumLevel(LogLevel.Information));

        MediaBuilder media = services.AddLingFanMedia();
        media.AddApple(apple => apple.EnableVideoToolboxZeroCopy = options.HardwareAcceleration);
        media.AddMetalRenderer();
        media.AddAwAuiVideoRenderer();
        media.AddCoreAudioOutput();
        return services;
    }
}
