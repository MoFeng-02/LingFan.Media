using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.UI;
using LingFan.Media.UI.AwAUI;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// AwAUI Linux 桌面应用：创建主窗口并把 <see cref="VideoPage"/> 挂到窗口内容。
/// </summary>
internal sealed class ProbeApp : Application
{
    private readonly IServiceProvider _provider;
    private readonly ProbeOptions _options;
    private readonly ProbeSession _session;

    /// <summary>
    /// 初始化 <see cref="ProbeApp"/> 的新实例。
    /// </summary>
    /// <param name="provider">应用服务容器（供 <see cref="VideoView"/> 解析渲染器工厂）。</param>
    /// <param name="options">探针选项。</param>
    /// <param name="session">自动播放与截图会话。</param>
    public ProbeApp(IServiceProvider provider, ProbeOptions options, ProbeSession session)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop)
            return;

        var videoView = new VideoView(_provider, "player");
        _session.AttachView(videoView);

        var window = new Window(new WindowOptions
        {
            Title = "AwAUI Linux Probe · LingFan.Media",
            Size = new Size(1200, 860),
        })
        {
            Content = new VideoPage(videoView, _options),
        };
        desktop.MainWindow = window;
        window.Opened += _ => _session.Begin(window.Close);
    }
}
