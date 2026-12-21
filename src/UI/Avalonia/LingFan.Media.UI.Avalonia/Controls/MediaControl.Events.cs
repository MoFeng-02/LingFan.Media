using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LingFan.Media.UI.Avalonia;

// MediaControl 的播放器事件与用户交互职责段（部分类，由 MediaControl.cs 按职责拆分，编译期等价）。
// 模板/样式属性与视觉树生命周期在主文件。
public sealed partial class MediaControl
{
    private void OnPlayerChanged(IMediaPlayer? oldPlayer, IMediaPlayer? newPlayer)
    {
        if (oldPlayer != null)
        {
            oldPlayer.StateChanged -= OnStateChanged;
            oldPlayer.PositionChanged -= OnPositionChanged;
        }

        _player = newPlayer;

        if (newPlayer != null)
        {
            newPlayer.StateChanged += OnStateChanged;
            newPlayer.PositionChanged += OnPositionChanged;

            // 同步初始值
            Position = newPlayer.Position;
            Duration = newPlayer.Duration;
            Volume = newPlayer.Volume;
            IsMuted = newPlayer.IsMuted;
            UpdatePlayButtonContent();
        }
    }

    private void OnStateChanged(object? sender, MediaStateChangedEventArgs e)
    {
        // UI 线程更新（事件可能从非 UI 线程触发）
        Dispatcher.UIThread.Post(() =>
        {
            if (_player != null)
            {
                Duration = _player.Duration;
                Position = _player.Position;
                UpdatePlayButtonContent();
            }
        });
    }

    private void OnPositionChanged(object? sender, TimeSpan e)
    {
        // 位置变化时更新进度条和时间显示
        Dispatcher.UIThread.Post(() =>
        {
            if (_suppressPositionUpdate)
                return;

            Position = e;

            if (_player != null && _player.Duration > TimeSpan.Zero)
            {
                Progress = (float)(e.TotalSeconds / _player.Duration.TotalSeconds);
            }
        });
    }

    /// <summary>
    /// 播放/暂停切换。返回 <see cref="Task"/> 供消费方 await。
    /// PlayAsync/PauseAsync 是接口契约（返回 Task.CompletedTask），此处 await 是真异步契约。
    /// </summary>
    public async Task TogglePlayPauseAsync()
    {
        if (_player == null)
            return;

        if (_player.State == MediaState.Playing)
        {
            await _player.PauseAsync();
        }
        else
        {
            await _player.PlayAsync();
        }
    }

    /// <summary>
    /// 定位到指定位置。返回 <see cref="Task"/> 供消费方 await。
    /// SeekAsync 包含真实 I/O（demuxer.SeekAsync）。
    /// </summary>
    /// <param name="position">目标位置。</param>
    public async Task SeekToAsync(TimeSpan position)
    {
        if (_player == null)
            return;

        _suppressPositionUpdate = true;
        try
        {
            await _player.SeekAsync(position);
        }
        finally
        {
            _suppressPositionUpdate = false;
        }
    }

    /// <summary>
    /// 设置音量。设置 Volume StyledProperty，由 OnPropertyChanged 传播到 Player。
    /// </summary>
    /// <param name="volume">音量 (0.0~1.0)。</param>
    public void SetVolume(float volume)
    {
        Volume = Math.Clamp(volume, 0f, 1f);
    }

    /// <summary>
    /// 切换静音。设置 IsMuted StyledProperty，由 OnPropertyChanged 传播到 Player。
    /// </summary>
    public void ToggleMute()
    {
        IsMuted = !IsMuted;
    }

    /// <summary>
    /// 播放按钮点击事件处理器。void 事件处理器（EventHandler 委托签名要求），
    /// 内部 fire-and-forget 调用 async Task 方法（**async void 绝对禁止**），
    /// 通过 SafeFireAndForget 捕获异常防止不可观测的 Task 异常。
    /// </summary>
    private void OnPlayButtonClick(object? sender, RoutedEventArgs e)
        => SafeFireAndForget(TogglePlayPauseAsync());

    /// <summary>
    /// 进度条拖拽 Seek 事件处理器。void 事件处理器（EventHandler&lt;SeekEventArgs&gt; 委托签名要求），
    /// 内部 fire-and-forget 调用 async Task 方法（**async void 绝对禁止**），
    /// 通过 SafeFireAndForget 捕获异常防止不可观测的 Task 异常。
    /// </summary>
    private void OnProgressBarSeek(object? sender, SeekEventArgs e)
        => SafeFireAndForget(SeekToAsync(e.Position));

    /// <summary>
    /// 安全 fire-and-forget：捕获异常防止不可观测的 Task 异常（UnobservedTaskException）。
    /// </summary>
    private static void SafeFireAndForget(Task task)
    {
        _ = task.ContinueWith(
            static t => { _ = t.Exception; },
            TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>
    /// 全屏按钮点击事件处理器。触发 FullscreenRequested 事件供消费方处理。
    /// </summary>
    private void OnFullscreenButtonClick(object? sender, RoutedEventArgs e)
        => FullscreenRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 根据当前播放器状态更新播放按钮内容（播放/暂停）。
    /// </summary>
    private void UpdatePlayButtonContent()
    {
        if (_playButton == null)
            return;

        _playButton.Content = _player != null && _player.State == MediaState.Playing
            ? "⏸"
            : "▶";
    }
}
