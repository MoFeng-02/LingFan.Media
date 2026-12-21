using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LingFan.Media.UI.Avalonia;

/// <summary>
/// 播放控制条控件。封装常用播放控件（播放/暂停、进度条、音量、时间、全屏）。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>：config/sync 分类——UI 绑定/命令路由，纯内存操作。
/// 播放控制方法返回 <see cref="Task"/>（<c>TogglePlayPauseAsync</c>/<c>SeekToAsync</c>），
/// 供消费方 <c>await</c>。void 事件处理器内 fire-and-forget 调用（<c>_ = SomeAsync()</c>），
/// **async void 绝对禁止**。</para>
/// <para><b>数据绑定</b>：使用 Avalonia 原生 StyledProperty，不依赖 MVVM 框架。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射。</para>
/// </remarks>
public sealed partial class MediaControl : TemplatedControl
{
    private IMediaPlayer? _player;
    private bool _suppressPositionUpdate;
    private Button? _playButton;
    private Button? _fullscreenButton;
    private ProgressBar? _progressBar;

    #region Events

    /// <summary>全屏按钮点击时触发。由消费方处理实际的全屏切换逻辑（窗口级操作）。</summary>
    public event EventHandler? FullscreenRequested;

    #endregion

    #region StyledProperties

    /// <summary>绑定播放器的 StyledProperty。</summary>
    public static readonly StyledProperty<IMediaPlayer?> PlayerProperty =
        AvaloniaProperty.Register<MediaControl, IMediaPlayer?>(nameof(Player));

    /// <summary>是否显示进度条。</summary>
    public static readonly StyledProperty<bool> ShowProgressBarProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(ShowProgressBar), defaultValue: true);

    /// <summary>是否显示音量控制。</summary>
    public static readonly StyledProperty<bool> ShowVolumeProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(ShowVolume), defaultValue: true);

    /// <summary>是否显示时间。</summary>
    public static readonly StyledProperty<bool> ShowTimeProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(ShowTime), defaultValue: true);

    /// <summary>是否显示全屏按钮。</summary>
    public static readonly StyledProperty<bool> ShowFullscreenProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(ShowFullscreen), defaultValue: true);

    /// <summary>是否允许拖拽进度条 Seek 的 StyledProperty。</summary>
    public static readonly StyledProperty<bool> IsSeekableProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(IsSeekable), defaultValue: true);

    /// <summary>是否自动隐藏。</summary>
    public static readonly StyledProperty<bool> AutoHideProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(AutoHide), defaultValue: false);

    /// <summary>自动隐藏延迟。</summary>
    public static readonly StyledProperty<TimeSpan> AutoHideDelayProperty =
        AvaloniaProperty.Register<MediaControl, TimeSpan>(nameof(AutoHideDelay), defaultValue: TimeSpan.FromSeconds(3));

    /// <summary>播放进度 (0.0~1.0) 的 StyledProperty。</summary>
    public static readonly StyledProperty<float> ProgressProperty =
        AvaloniaProperty.Register<MediaControl, float>(nameof(Progress));

    /// <summary>当前位置的 StyledProperty。</summary>
    public static readonly StyledProperty<TimeSpan> PositionProperty =
        AvaloniaProperty.Register<MediaControl, TimeSpan>(nameof(Position));

    /// <summary>总时长的 StyledProperty。</summary>
    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<MediaControl, TimeSpan>(nameof(Duration));

    /// <summary>音量 (0.0~1.0) 的 StyledProperty。</summary>
    public static readonly StyledProperty<float> VolumeProperty =
        AvaloniaProperty.Register<MediaControl, float>(nameof(Volume), defaultValue: 1.0f);

    /// <summary>是否静音的 StyledProperty。</summary>
    public static readonly StyledProperty<bool> IsMutedProperty =
        AvaloniaProperty.Register<MediaControl, bool>(nameof(IsMuted));

    #endregion

    #region StyledProperty Accessors

    /// <summary>绑定播放器。</summary>
    public IMediaPlayer? Player
    {
        get => GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>是否显示进度条。</summary>
    public bool ShowProgressBar
    {
        get => GetValue(ShowProgressBarProperty);
        set => SetValue(ShowProgressBarProperty, value);
    }

    /// <summary>是否显示音量控制。</summary>
    public bool ShowVolume
    {
        get => GetValue(ShowVolumeProperty);
        set => SetValue(ShowVolumeProperty, value);
    }

    /// <summary>是否显示时间。</summary>
    public bool ShowTime
    {
        get => GetValue(ShowTimeProperty);
        set => SetValue(ShowTimeProperty, value);
    }

    /// <summary>是否显示全屏按钮。</summary>
    public bool ShowFullscreen
    {
        get => GetValue(ShowFullscreenProperty);
        set => SetValue(ShowFullscreenProperty, value);
    }

    /// <summary>是否允许拖拽进度条 Seek。</summary>
    public bool IsSeekable
    {
        get => GetValue(IsSeekableProperty);
        set => SetValue(IsSeekableProperty, value);
    }

    /// <summary>是否自动隐藏。</summary>
    public bool AutoHide
    {
        get => GetValue(AutoHideProperty);
        set => SetValue(AutoHideProperty, value);
    }

    /// <summary>自动隐藏延迟。</summary>
    public TimeSpan AutoHideDelay
    {
        get => GetValue(AutoHideDelayProperty);
        set => SetValue(AutoHideDelayProperty, value);
    }

    /// <summary>播放进度 (0.0~1.0)。</summary>
    public float Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, Math.Clamp(value, 0f, 1f));
    }

    /// <summary>当前位置。</summary>
    public TimeSpan Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    /// <summary>总时长。</summary>
    public TimeSpan Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    /// <summary>音量 (0.0~1.0)。</summary>
    public float Volume
    {
        get => GetValue(VolumeProperty);
        set => SetValue(VolumeProperty, Math.Clamp(value, 0f, 1f));
    }

    /// <summary>是否静音。</summary>
    public bool IsMuted
    {
        get => GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    #endregion

    /// <inheritdoc/>
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        // 解绑旧控件（模板可能被重新应用）
        if (_playButton != null)
            _playButton.Click -= OnPlayButtonClick;
        if (_fullscreenButton != null)
            _fullscreenButton.Click -= OnFullscreenButtonClick;
        if (_progressBar != null)
            _progressBar.Seek -= OnProgressBarSeek;

        // 查找模板中的控件并绑定事件
        _playButton = e.NameScope.Find<Button>("PART_PlayButton");
        _fullscreenButton = e.NameScope.Find<Button>("PART_FullscreenButton");
        _progressBar = e.NameScope.Find<ProgressBar>("PART_ProgressBar");

        if (_playButton != null)
            _playButton.Click += OnPlayButtonClick;
        if (_fullscreenButton != null)
            _fullscreenButton.Click += OnFullscreenButtonClick;
        if (_progressBar != null)
            _progressBar.Seek += OnProgressBarSeek;

        // 同步当前播放状态到按钮内容
        UpdatePlayButtonContent();
    }

    /// <inheritdoc/>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        // 重新挂载到视觉树后，如果 Player 已绑定但事件未订阅，重新订阅
        if (Player != null && _player == null)
        {
            _player = Player;
            _player.StateChanged += OnStateChanged;
            _player.PositionChanged += OnPositionChanged;
            UpdatePlayButtonContent();
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        // 从视觉树分离时取消订阅事件，防止内存泄漏（Player 可能是长生命周期对象）
        if (_player != null)
        {
            _player.StateChanged -= OnStateChanged;
            _player.PositionChanged -= OnPositionChanged;
            _player = null;
        }
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == PlayerProperty)
        {
            OnPlayerChanged(change.OldValue as IMediaPlayer, change.NewValue as IMediaPlayer);
        }
        else if (change.Property == VolumeProperty && _player != null)
        {
            _player.Volume = Volume;
        }
        else if (change.Property == IsMutedProperty && _player != null)
        {
            _player.IsMuted = IsMuted;
        }
    }
}
