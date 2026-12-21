using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui;

// VideoView 的播放器绑定职责段（部分类，按职责拆分，编译期等价）。
// 属性变化路由、事件订阅生命周期与帧投递；渲染器回退链在 RendererChain 段。
public sealed partial class VideoView
{
    /// <summary>
    /// 绑定的播放器变化时触发。
    /// </summary>
    /// <param name="oldPlayer">旧播放器。</param>
    /// <param name="newPlayer">新播放器。</param>
    /// <remarks>
    /// <b>调用方契约</b>：消费方应先 <c>await player.OpenAsync()</c> 完成（Session 就绪后），
    /// 再把 player 赋给 <see cref="Player"/>。本方法由 BindableProperty 回调驱动，
    /// 签名不可改为 Task（<b>async void 绝对禁止</b>），因此不能在此 await 打开过程。
    /// </remarks>
    private void OnPlayerChanged(IMediaPlayer? oldPlayer, IMediaPlayer? newPlayer)
    {
        if (oldPlayer != null)
            DetachPlayer();

        if (newPlayer != null)
            AttachPlayer(newPlayer);

        PlayerChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>绑定播放器后触发（<see cref="Player"/> 已切换完成）。</summary>
    public event EventHandler? PlayerChanged;

    /// <summary>绑定播放器：订阅状态与字幕事件，并按需接上视频帧 sink。</summary>
    /// <param name="player">要绑定的播放器。</param>
    private void AttachPlayer(IMediaPlayer player)
    {
        _player = player;
        player.StateChanged += OnPlayerStateChanged;
        player.SubtitleReceived += OnSubtitleReceived;

        UpdateVideoSinkSubscription();

        IsLoading = player.Session is null;
    }

    /// <summary>解绑播放器：退订全部事件（避免管线线程继续向已解绑播放器投递帧）。</summary>
    private void DetachPlayer()
    {
        if (_player is null)
            return;

        if (_videoSinkSubscribed)
        {
            _player.VideoFrameAvailable -= PresentFrame;
            _videoSinkSubscribed = false;
        }

        _player.StateChanged -= OnPlayerStateChanged;
        _player.SubtitleReceived -= OnSubtitleReceived;
        _player = null;
    }

    /// <summary>
    /// 视频帧 sink 订阅收敛：只要有播放器且渲染器已就绪就订阅，否则退订。幂等。
    /// </summary>
    /// <remarks>
    /// <para><b>所有渲染器共用同一条通道</b>：有头与无头统一经 <see cref="IMediaPlayer.VideoFrameAvailable"/> 收帧，
    /// 渲染器只负责「把帧画到宿主表面」，帧从哪来不由它决定。这样新增平台实现无需改动管线。</para>
    /// <para><b>为什么必须有渲染器才订阅</b>：没有渲染器时收到帧只能丢弃，
    /// 白白占用管线线程的同步回调预算，且会掩盖「渲染器没起来」这个真实故障。</para>
    /// </remarks>
    private void UpdateVideoSinkSubscription()
    {
        var shouldSubscribe = _player != null && _renderer != null;

        if (shouldSubscribe && !_videoSinkSubscribed)
        {
            _player!.VideoFrameAvailable += PresentFrame;
            _videoSinkSubscribed = true;
        }
        else if (!shouldSubscribe && _videoSinkSubscribed)
        {
            _player?.VideoFrameAvailable -= PresentFrame;
            _videoSinkSubscribed = false;
        }
    }

    /// <summary>
    /// 管线线程投递的视频帧入口：直接交给渲染器上屏。
    /// </summary>
    /// <param name="frame">视频帧（<b>只读借用</b>语义）。</param>
    /// <remarks>
    /// <para><b>绝不 Dispose 帧</b>：管线以只读借用方式投递，帧的所有权仍在管线。
    /// 在多播（多个订阅者）场景下，这里 Dispose 会让后续订阅者读到已释放内存。</para>
    /// <para><b>TOCTOU</b>：先取局部变量再判空。渲染器可能在本线程执行期间被 UI 线程换掉，
    /// 但换掉时旧实例不会立即销毁（<see cref="DetachRenderer"/> 里的 Dispose 可能正在并发执行），
    /// 因此仍以「捕获到的实例非空即调用」为准——渲染器内部必须对并发的 Present/Detach 自保。</para>
    /// <para><b>线程</b>：本方法由管线线程调用，不得触碰任何 UI 对象。</para>
    /// </remarks>
    private void PresentFrame(VideoFrame frame)
    {
        var renderer = _renderer;
        if (renderer is null)
            return;

        try
        {
            renderer.Present(frame);
        }
        catch (ObjectDisposedException)
        {
            // 渲染器正在被 UI 线程拆除：本帧丢弃即可，不是错误。
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "渲染器 Present 抛出异常（本帧丢弃，渲染器可能已失效）。");
        }
    }

    /// <summary>播放器状态变化：切换 <see cref="IsLoading"/>（切回 UI 线程）。</summary>
    /// <param name="sender">事件源。</param>
    /// <param name="e">状态变更参数。</param>
    private void OnPlayerStateChanged(object? sender, MediaStateChangedEventArgs e)
    {
        // StateChanged 可能来自非 UI 线程，BindableProperty 只能在 UI 线程改。
        Dispatcher.Dispatch(() =>
        {
            IsLoading = e.NewState is MediaState.Opening or MediaState.Buffering;
        });
    }

    /// <summary>字幕帧到达：当前仅记录日志，字幕叠加由渲染器负责。</summary>
    /// <param name="sender">事件源。</param>
    /// <param name="subtitle">字幕帧（null = 清空）。</param>
    private void OnSubtitleReceived(object? sender, SubtitleFrame? subtitle)
    {
        _ = sender;
        _ = subtitle;
        // 字幕渲染（文字栅格化 + 叠加）与视频帧同属「画到宿主表面」，
        // 由渲染器在自己的绘制会话里合成；控件层不持有任何绘制资源。
    }
}
