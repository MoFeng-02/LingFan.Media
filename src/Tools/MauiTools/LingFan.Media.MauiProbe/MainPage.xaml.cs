using LingFan.Media.Abstractions;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Dispatching;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.MauiProbe;

/// <summary>
/// 零拷贝上屏探针页：把平台硬解帧经 MAUI <c>VideoView</c> 直出
/// （Windows Win2D 画布 / Android GLES / Apple Metal）。
/// </summary>
/// <remarks>
/// <para><b>探针要回答的问题</b>：MAUI 控件内能否做到「0 拷贝 + 无空域 + 控件级直出」。
/// 判定依据不是「有没有画面」，而是日志与计数里出现：</para>
/// <list type="number">
/// <item><description>渲染器链最终选中平台专属渲染器工厂（如 <c>Win2DVideoRendererFactory</c>、<c>MetalRendererFactory</c>），而非回退；</description></item>
/// <item><description>帧走零拷贝 GPU 路径（硬解纹理直接导入/采样），而不是 CPU 缓冲兜底；</description></item>
/// <item><description>连续无 <c>Unhealthy</c>，帧计数持续增长。</description></item>
/// </list>
/// <para><b>为什么由页面持 IServiceProvider 并显式赋给控件</b>：MAUI 控件不是 DI 构造的，
/// 没有构造注入通道；<c>VideoView.Services</c> 就是这条显式注入缝（与 Avalonia 层同构）。</para>
/// </remarks>
public partial class MainPage : ContentPage
{
    private readonly IServiceProvider _services;
    private readonly ILogger<MainPage>? _logger;
    private IMediaPlayer? _player;
    private IDispatcherTimer? _statsTimer;
    private bool _busy;

    // 平台验收钩子：Android 部分类挂 AHB 所有权验收（其余平台无实现，调用被编译期擦除）。
    partial void OnPlayerCreated(IMediaPlayer player);
    partial void OnPlaybackEnded();
    partial void OnPlayerReleasing();

    /// <summary>构造探针页。</summary>
    /// <param name="services">应用服务容器（解析播放器工厂与日志）。</param>
    public MainPage(IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
        _logger = services.GetService<ILogger<MainPage>>();

        // 控件不是 DI 构造的，服务容器只能显式注入。
        Video.Services = services;

        // 自动开播：探针的价值在于「跑起来就能看结论」，不该依赖人手点一下。
        Loaded += OnPageLoaded;
    }

    // 事件处理器一律 void 壳 + 独立 async Task 方法（异常在方法内兜住）：
    // 不用 async void，避免异常绕过调用方直接击穿进程。
    private void OnPageLoaded(object? sender, EventArgs e)
    {
        Loaded -= OnPageLoaded;
        _ = AutoOpenAsync();
    }

    private async Task AutoOpenAsync()
    {
        try
        {
            await Task.Delay(300);
            await OpenPlayerAsync();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"自动开播失败：{ex.Message}";
            _logger?.LogError(ex, "探针自动开播失败。");
        }
    }

    private void OnOpenClicked(object? sender, EventArgs e) => _ = OpenPlayerAsync();

    private async Task OpenPlayerAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        OpenBtn.IsEnabled = false;
        try
        {
            await DisposePlayerAsync();

            string path = await ResolveSamplePathAsync();
            if (!File.Exists(path))
            {
                StatusLabel.Text = $"找不到测试素材：{path}";
                return;
            }

            IMediaPlayerFactory factory = _services.GetRequiredService<IMediaPlayerFactory>();
            IMediaPlayer player = factory.Create();
            _player = player;
            OnPlayerCreated(player);
            player.StateChanged += OnPlayerStateChanged;
            player.ErrorOccurred += OnPlayerError;

            StatusLabel.Text = "正在打开…";
            await player.OpenAsync(new FileMediaSource(path), CancellationToken.None);

            // 先挂播放器再播：VideoView 在 Player 变化时会重新订阅 VideoFrameAvailable。
            Video.Player = player;
            StatusLabel.Text = $"已打开 {player.Duration:g}，正在播放…";

            await player.PlayAsync();

            PauseBtn.IsEnabled = true;
            StopBtn.IsEnabled = true;
            StartStats();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"失败：{ex.Message}";
            _logger?.LogError(ex, "探针打开媒体失败。");
        }
        finally
        {
            _busy = false;
            OpenBtn.IsEnabled = true;
        }
    }

    private void OnPauseClicked(object? sender, EventArgs e) => _ = TogglePauseAsync();

    private async Task TogglePauseAsync()
    {
        if (_player is null)
        {
            return;
        }

        try
        {
            if (_player.State == MediaState.Playing)
            {
                await _player.PauseAsync();
                PauseBtn.Text = "继续";
            }
            else
            {
                await _player.PlayAsync();
                PauseBtn.Text = "暂停";
            }
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"暂停/继续失败：{ex.Message}";
        }
    }

    private void OnStopClicked(object? sender, EventArgs e) => _ = StopPlayerAsync();

    private async Task StopPlayerAsync()
    {
        try
        {
            await DisposePlayerAsync();
            Video.Player = null;
            StatusLabel.Text = "已停止";
            StatsLabel.Text = string.Empty;
            PauseBtn.IsEnabled = false;
            StopBtn.IsEnabled = false;
            PauseBtn.Text = "暂停";
        }
        catch (Exception ex)
        {
            StatusLabel.Text = $"停止失败：{ex.Message}";
            _logger?.LogError(ex, "探针停止失败。");
        }
    }

    private void OnPlayerStateChanged(object? sender, MediaStateChangedEventArgs e)
    {
        // 事件来自解码线程，切回 UI 线程再碰控件。
        Dispatcher.Dispatch(() =>
        {
            if (e.NewState == MediaState.Ended)
            {
                OnPlaybackEnded();
                StatusLabel.Text = "播放结束";
                PauseBtn.IsEnabled = false;
            }
        });
    }

    private void OnPlayerError(object? sender, MediaErrorEventArgs e)
    {
        Dispatcher.Dispatch(() => StatusLabel.Text = $"播放错误：{e.Message}");
    }

    private void StartStats()
    {
        _statsTimer?.Stop();
        IDispatcherTimer timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) =>
        {
            if (_player is null)
            {
                return;
            }

            StatsLabel.Text =
                $"位置 {_player.Position:hh\\:mm\\:ss} / {_player.Duration:hh\\:mm\\:ss}　" +
                $"状态 {_player.State}　渲染器 {Video.ActiveRendererFactory?.Name ?? "未就绪"}";

            // 真机 logcat 不可读时，链失败原因经内存日志汇显示在状态栏。
            if (ProbeLogSink.LatestWarning is { } warning)
                StatsLabel.Text += $"\n链日志 {warning}";
            if (ProbeLogSink.LatestDiag is { } diag)
                StatsLabel.Text += $"\n诊断 {diag}";
        };
        timer.Start();
        _statsTimer = timer;
    }

    /// <summary>
    /// 解析测试素材的实际路径。
    /// </summary>
    /// <returns>可直接交给 <c>FileMediaSource</c> 的文件系统路径。</returns>
    /// <remarks>
    /// <para><b>平台素材位置不同</b>：Windows 的素材随构建复制到输出目录，文件系统路径直接可播；
    /// Android 与 Apple（iOS / Mac Catalyst）的素材是应用包资产（<c>MauiAsset</c>），包内没有可读的文件系统路径，
    /// 必须先经 <c>FileSystem.OpenAppPackageFileAsync</c> 解到缓存目录。
    /// Android 按工程里的 Link 路径放在 <c>Resources/Video/sample.mp4</c>；
    /// Apple 应用包根目录不允许名为 <c>Resources</c> 的顶层目录，包内路径是 <c>Video/sample.mp4</c>。</para>
    /// <para>解析失败返回空串，由调用方如实报「找不到素材」，不做静默兜底。</para>
    /// </remarks>
    private static async Task<string> ResolveSamplePathAsync()
    {
#if ANDROID || IOS || MACCATALYST
#if ANDROID
        const string assetName = "Resources/Video/sample.mp4";
#else
        const string assetName = "Video/sample.mp4";
#endif
        string target = Path.Combine(FileSystem.CacheDirectory, "sample.mp4");

        try
        {
            await using Stream source = await FileSystem.OpenAppPackageFileAsync(assetName);
            await using FileStream destination = File.Create(target);
            await source.CopyToAsync(destination);
            return target;
        }
        catch (FileNotFoundException)
        {
            return string.Empty;
        }
#else
        await Task.CompletedTask;
        return Path.Combine(AppContext.BaseDirectory, "Resources", "Video", "sample.mp4");
#endif
    }

    private async Task DisposePlayerAsync()
    {
        _statsTimer?.Stop();
        _statsTimer = null;

        if (_player is null)
        {
            return;
        }

        _player.StateChanged -= OnPlayerStateChanged;
        _player.ErrorOccurred -= OnPlayerError;
        OnPlayerReleasing();
        IMediaPlayer player = _player;
        _player = null;
        try
        {
            await player.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "释放播放器时抛出异常（忽略）。");
        }
    }
}
