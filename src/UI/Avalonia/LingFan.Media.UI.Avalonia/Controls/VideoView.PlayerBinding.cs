using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

// VideoView 的播放器绑定职责段：属性变化路由与播放器事件订阅生命周期。（部分类，按职责拆分，编译期等价）。
public sealed partial class VideoView : Control, IRenderTarget
{
// OnPlayerChanged 是 Player 属性变化回调（void 回调不可改签名）；Attach/DetachPlayer 管订阅与 Sink 接线；OnPlayerStateChanged 同步 IsLoading 状态。
    /// <summary>
    /// 绑定的播放器变化时触发。void 回调不可改签名（<b>async void 绝对禁止</b>）。
    /// </summary>
    /// <remarks>
    /// <b>调用方契约</b>：消费方应先 <c>await player.OpenAsync()</c> 完成（Session 就绪后），
    /// 再将 player 绑定到 <see cref="Player"/> 属性。此方法是 void 回调不可改签名为 Task/ValueTask，
    /// 因此不能在此方法内 await OpenAsync。
    /// </remarks>
    private void OnPlayerChanged(IMediaPlayer? oldPlayer, IMediaPlayer? newPlayer)
    {
        if (oldPlayer != null)
        {
            DetachPlayer();
        }

        if (newPlayer != null)
        {
            AttachPlayer(newPlayer);
        }

        PlayerChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 绑定播放器：订阅事件 + 检查 Session 是否已就绪。
    /// </summary>
    /// <remarks>
    /// <b>调用方契约</b>：消费方应先 <c>await player.OpenAsync()</c> 完成（Session 就绪后），
    /// 再将 player 绑定到 <see cref="Player"/> 属性。
    /// 此方法由 void 回调 <see cref="OnPlayerChanged"/> 调用，不可改签名为 Task/ValueTask（<b>async void 绝对禁止</b>）。
    /// </remarks>
    private void AttachPlayer(IMediaPlayer player)
    {
        _player = player;
        player.StateChanged += OnPlayerStateChanged;
        player.SubtitleReceived += OnSubtitleReceived;

        // 若当前为 Skia 软渲染 Presenter，订阅视频帧 sink（管线线程同步投递帧）。
        // D3D11 原生 GPU 模式不订阅——管线直接 Present 到已 Attach 的共享 SwapChain。
        UpdateVideoSinkSubscription();

        // 如果 Session 已就绪（OpenAsync 已完成），直接附加渲染器
        if (player.Session != null)
        {
            IsLoading = false;
        }
        else
        {
            IsLoading = true;
        }
    }

    /// <summary>
    /// 解绑播放器：取消订阅事件。
    /// </summary>
    private void DetachPlayer()
    {
        if (_player == null)
            return;

        // 退订视频帧 sink（避免管线线程继续向已解绑 Player 投递帧）
        if (_videoSinkSubscribed)
        {
            _player.VideoFrameAvailable -= PresentFrame;
            _videoSinkSubscribed = false;
        }

        _player.StateChanged -= OnPlayerStateChanged;
        _player.SubtitleReceived -= OnSubtitleReceived;
        _player = null;
        _currentSubtitle = null;
    }

    /// <summary>
    /// 视频帧 sink 订阅收敛：所有渲染器均经统一 <see cref="IMediaPlayer.VideoFrameAvailable"/>
    /// 接收帧（有头与无头共用同一条 FrameChannel）。只要已绑定 Player 且渲染器就绪即订阅，
    /// <see cref="PresentFrame"/> 内部调用 <c>_renderer.Present(frame)</c>。
    /// 幂等（由 <c>_videoSinkSubscribed</c> 标记防重复订阅）。
    /// </summary>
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

    private void OnPlayerStateChanged(object? sender, MediaStateChangedEventArgs e)
    {
        // StateChanged 事件可能从非 UI 线程触发，必须切换到 UI 线程设置 StyledProperty
        Dispatcher.UIThread.Post(() =>
        {
            if (e.NewState == MediaState.Playing || e.NewState == MediaState.Paused)
            {
                IsLoading = false;
            }
            else if (e.NewState == MediaState.Opening || e.NewState == MediaState.Buffering)
            {
                IsLoading = true;
            }
        });
    }

}
