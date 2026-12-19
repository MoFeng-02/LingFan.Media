using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.iOS;
using AwAUI.Platform;
using AwAUI.Rhi.Metal;
using AwAUI.Text;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.Backends.Apple;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.AVAudioEngine;
using LingFan.Media.Renderers.Metal;
using LingFan.Media.UI.AwAUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// AwAUI iOS 演示工具入口：用 UIKit 启动应用，装配 Apple 后端、Metal 共享设备与 AwAUI 视频渲染器。
/// </summary>
public static class Program
{
    /// <summary>iOS 进程入口。</summary>
    /// <param name="args">命令行参数，见 <see cref="ProbeOptions"/>。</param>
    public static void Main(string[] args)
    {
        AwAuiSimulatorWorkarounds.Apply();
        ProbeOptions options;
        try
        {
            options = ProbeOptions.Parse(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AwAUITools] 参数错误：{ex.Message}");
            return;
        }

        if (!options.HardwareAcceleration)
            Environment.SetEnvironmentVariable("LINGFAN_APPLE_VT_FORCE_SW", "1");

        IosApplication.Run(args, platform => Attach(platform, options));
    }

    private static IDisposable Attach(IosPlatform platform, ProbeOptions options)
    {
        ServiceProvider provider = BuildServices(options).BuildServiceProvider();
        ILoggerFactory loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        IMediaPlayer player = provider.GetRequiredService<IMediaPlayer>();
        var session = new ProbeSession(
            options, player, loggerFactory.CreateLogger<ProbeSession>());
        ILogger hostLogger = loggerFactory.CreateLogger("AwAUI");

        RenderBackend renderer = AwAUI.Rhi.Metal.MetalRenderer.Create(preferGpu: true);
        SystemFontProvider fontProvider = platform.GetService<SystemFontProvider>() ?? SystemFonts.Default;
        var fonts = new FontCollection { SystemFonts = fontProvider };
        var textEngine = new DefaultTextEngine(fonts);

        var videoView = new VideoView(provider, "player");
        session.AttachView(videoView);
        var root = new VideoPage(videoView, options);
        UIHost host = AwApp.CreateHost(
            platform, new WindowOptions { Title = "AwAUI iOS Probe" }, renderer, textEngine, root);
        host.ClearColor = new Color(11, 18, 32, 255);
        host.RequestFrame();

        ProbeRuntime.Host = host;
        ProbeRuntime.RendererName = renderer.Name;
        hostLogger.LogInformation(
            "[AWAUI-HOST] renderer={Renderer} capabilities={Capabilities}",
            renderer.Name, renderer.Capabilities);
        renderer.Degraded += message =>
        {
            Interlocked.Increment(ref ProbeRuntime.DegradedCount);
            hostLogger.LogWarning("[AWAUI-DEGRADED] {Message}", message);
        };

        session.Begin();
        return new AppSession(host, renderer, provider);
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
        media.AddAvAudioEngineOutput();
        return services;
    }

    private sealed class AppSession : IDisposable
    {
        private readonly UIHost _host;
        private readonly RenderBackend _renderer;
        private readonly ServiceProvider _provider;
        private bool _disposed;

        public AppSession(UIHost host, RenderBackend renderer, ServiceProvider provider)
        {
            _host = host;
            _renderer = renderer;
            _provider = provider;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _host.Dispose();
            _renderer.Dispose();
            _provider.Dispose();
        }
    }
}
