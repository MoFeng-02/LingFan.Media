using System.Globalization;
using Android.App;
using Android.Content.PM;
using Android.OS;
using AwAUI;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.Gles;
using AwAUI.Text;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.AwAUITools.Android.Logging;
using LingFan.Media.Backends.MediaCodec;
using LingFan.Media.Backends.MediaCodec.Decoders;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.UI.AwAUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using AwAuiVideoView = LingFan.Media.UI.AwAUI.VideoView;

namespace LingFan.Media.AwAUITools.Android;

/// <summary>
/// AwAUI Android 演示 Activity：装配 MediaCodec 与 AwAUI 视频渲染器，承载共享页面与自动播放会话。
/// </summary>
[Activity(
    Label = "AwAUI Android Probe",
    MainLauncher = true,
    Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize
        | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode | ConfigChanges.FontScale)]
public sealed class MainActivity : AwAUIAndroidActivity
{
    /// <inheritdoc/>
    protected override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        try
        {
            return Attach(platform);
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.WriteLine(global::Android.Util.LogPriority.Error, "DOTNET",
                "[AwAUITools] Android 探针启动失败: " + ex);
            throw;
        }
    }

    private IDisposable Attach(AndroidPlatform platform)
    {
        bool hardware = !string.Equals(Intent?.GetStringExtra("mode"), "sw", StringComparison.OrdinalIgnoreCase);
        bool gpu = !string.Equals(Intent?.GetStringExtra("backend"), "software", StringComparison.OrdinalIgnoreCase);
        double duration = 12;
        if (double.TryParse(Intent?.GetStringExtra("duration"), NumberStyles.Float, CultureInfo.InvariantCulture,
                out double requested) && requested > 0 && !double.IsInfinity(requested))
            duration = requested;

        ProbeOptions options = ProbeOptions.ForAndroid(PrepareSampleMedia(), hardware, gpu, duration);
        ServiceProvider provider = BuildServices(options).BuildServiceProvider();
        ILoggerFactory loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        IMediaPlayer player = provider.GetRequiredService<IMediaPlayer>();
        var session = new ProbeSession(options, player, loggerFactory.CreateLogger<ProbeSession>());
        ILogger hostLogger = loggerFactory.CreateLogger("AwAUI");

        RenderBackend renderer = options.GpuRenderer
            ? GlesRenderer.Create(preferGpu: true)
            : new SoftwareRenderBackend();
        SystemFontProvider fontProvider = platform.GetService<SystemFontProvider>() ?? SystemFonts.Default;
        var fonts = new FontCollection { SystemFonts = fontProvider };
        var textEngine = new DefaultTextEngine(fonts);

        var videoView = new AwAuiVideoView(provider, "player");
        session.AttachView(videoView);
        var root = new VideoPage(videoView, options);
        UIHost host = AwApp.CreateHost(
            platform, new WindowOptions { Title = "AwAUI Android Probe" }, renderer, textEngine, root);
        host.ClearColor = new Color(11, 18, 32, 255);
        host.RequestFrame();

        ProbeRuntime.Host = host;
        ProbeRuntime.RendererName = renderer.Name;
        hostLogger.LogInformation(
            "[AWAUI-HOST] renderer={Renderer} capabilities={Capabilities} mode={Mode}",
            renderer.Name, renderer.Capabilities, options.ModeTag);
        renderer.Degraded += message =>
        {
            Interlocked.Increment(ref ProbeRuntime.DegradedCount);
            hostLogger.LogWarning("[AWAUI-DEGRADED] {Message}", message);
        };

        session.Begin();
        return new AppSession(host, renderer, provider);
    }

    private string PrepareSampleMedia()
    {
        string? custom = Intent?.GetStringExtra("file");
        if (!string.IsNullOrWhiteSpace(custom) && File.Exists(custom))
            return custom;

        string directory = FilesDir?.AbsolutePath ?? CacheDir!.AbsolutePath;
        string target = Path.Combine(directory, "sample.mp4");
        if (!File.Exists(target) || new FileInfo(target).Length == 0)
        {
            using Stream source = Assets!.Open("sample.mp4");
            using FileStream output = File.Create(target);
            source.CopyTo(output);
        }

        return target;
    }

    private static IServiceCollection BuildServices(ProbeOptions options)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder
            .ClearProviders()
            .AddProvider(new LogCatLoggerProvider())
            .SetMinimumLevel(LogLevel.Information));

        // 探针的 --no-hw 同时切换软件解码器与 CPU 帧；须在解码器创建前设置全局策略。
        AndroidVideoDecodePolicy.ForceSoftwareDecoder = !options.HardwareAcceleration;
        MediaBuilder media = services.AddLingFanMedia();
        media.AddMediaCodec(codec => codec.EnableHardwareZeroCopy = options.HardwareAcceleration);
        media.AddAwAuiVideoRenderer();
        media.AddSilentAudioOutput();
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
