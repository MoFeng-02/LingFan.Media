using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LingFan.Media.Abstractions;
using LingFan.Media.UI.Avalonia;
using LingFan.Media.Sources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.AvaloniaTools.iOS;

/// <summary>
/// Avalonia iOS 探针页：承载 <see cref="VideoView"/> 并自动播放随包样例视频。
/// </summary>
public sealed class ProbePage : UserControl
{
    private readonly IServiceProvider _services;
    private readonly ILogger _logger;
    private readonly VideoView _video;
    private readonly TextBlock _status;
    private readonly DispatcherTimer _timer;
    private IMediaPlayer? _player;

    /// <summary>
    /// 初始化 <see cref="ProbePage"/> 的新实例。
    /// </summary>
    /// <param name="services">已装配的媒体服务容器。</param>
    public ProbePage(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<ProbePage>();
        _video = new VideoView
        {
            Services = services,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _status = new TextBlock
        {
            Margin = new Thickness(12),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.LightGray,
            Text = "正在准备播放…",
        };
        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Background = Brushes.Black,
            Children =
            {
                _video,
                _status,
            },
        };
        Grid.SetRow(_status, 1);
        Content = grid;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => UpdateStatus();
    }

    /// <summary>打开并循环报告随包样例的播放状态；失败时只把错误写到状态文本与日志。</summary>
    /// <returns>自动播放流程的任务。</returns>
    public async Task AutoPlayAsync()
    {
        try
        {
            await Task.Delay(1000);
            string path = Path.Combine(AppContext.BaseDirectory, "Video", "sample.mp4");
            _logger.LogInformation("[AVALONIA-IOS] sample={Path} exists={Exists}", path, File.Exists(path));
            var factory = _services.GetRequiredService<IMediaPlayerFactory>();
            _player = factory.Create();
            await _player.OpenAsync(new FileMediaSource(path));
            _video.Player = _player;
            await _player.PlayAsync();
            _timer.Start();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AVALONIA-IOS] 自动播放失败。");
            _status.Text = $"自动播放失败：{ex.Message}";
        }
    }

    private void UpdateStatus()
    {
        if (_player is null)
            return;
        _status.Text = $"状态 {_player.State} · 样例 Video/sample.mp4";
    }
}
