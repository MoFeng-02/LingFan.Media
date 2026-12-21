using System.Runtime.InteropServices;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

// VLCNativeDemuxer 的播放器事件段：订阅 libvlc EndReached / EncounteredError，把播放结束或播放错误
// 转换为帧通道 EOS（ReadPacketAsync 据此返回 null），并把自然结束后的定位重播恢复为可写入的新通道。
internal sealed partial class VLCNativeDemuxer
{
    // 事件管理器句柄：订阅后非零，Close 退订并置零。
    private nint _eventManager;
    // 结束意图标志：0=未到达，1=已到达（事件回调或 Close 置位；定位回跳清零）。
    private int _endSignaled;

    /// <summary>订阅 libvlc 播放器事件（在 <see cref="StartPlayback"/> 创建播放器后调用）。</summary>
    private void AttachPlayerEvents(nint mediaPlayer)
    {
        nint manager = LibVlcNative.libvlc_media_player_event_manager(mediaPlayer);
        if (manager == IntPtr.Zero)
        {
            _logger.LogWarning("libvlc_media_player_event_manager 返回空句柄，无法订阅播放结束事件");
            return;
        }

        nint callback = Marshal.GetFunctionPointerForDelegate(_eventCb);
        int endRc = LibVlcNative.libvlc_event_attach(
            manager, LibVlcTypes.EventMediaPlayerEndReached, callback, IntPtr.Zero);
        int errorRc = LibVlcNative.libvlc_event_attach(
            manager, LibVlcTypes.EventMediaPlayerEncounteredError, callback, IntPtr.Zero);
        _eventManager = manager;
        if (endRc != 0 || errorRc != 0)
        {
            _logger.LogWarning(
                "libvlc 播放器事件订阅未完全成功：EndReached={EndRc} EncounteredError={ErrorRc}",
                endRc, errorRc);
        }
    }

    /// <summary>退订播放器事件；必须在停止与释放原生播放器之前调用。</summary>
    private void DetachPlayerEvents()
    {
        nint manager = _eventManager;
        if (manager == IntPtr.Zero)
            return;
        _eventManager = IntPtr.Zero;
        nint callback = Marshal.GetFunctionPointerForDelegate(_eventCb);
        try
        {
            LibVlcNative.libvlc_event_detach(manager, LibVlcTypes.EventMediaPlayerEndReached, callback, IntPtr.Zero);
            LibVlcNative.libvlc_event_detach(manager, LibVlcTypes.EventMediaPlayerEncounteredError, callback, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "libvlc 播放器事件退订异常");
        }
    }

    /// <summary>
    /// libvlc 事件回调（libvlc 内部线程）：只登记结束意图；不得调用任何 libvlc 控制函数
    /// （回调内 stop/release 会重入死锁），异常不得穿透原生边界。
    /// </summary>
    private void OnMediaPlayerEvent(IntPtr args, IntPtr userData)
    {
        _ = args;
        _ = userData;
        try
        {
            SignalPlaybackEnd();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "VLC 播放结束事件处理异常");
        }
    }

    /// <summary>登记播放结束并完成帧通道；有音频释放线程运行时由其排空抖动缓冲后再完成。</summary>
    private void SignalPlaybackEnd()
    {
        if (Interlocked.Exchange(ref _endSignaled, 1) != 0)
            return;
        // 音频释放线程还在跑：它收到结束标志后把抖动缓冲中已到达的 PCM 全部送入通道再完成两通道，
        // 避免 VLC 提前宣告 EndReached（amem 回调即时返回）时截断尚未转交的音频。
        if (_audioReleaseTask is not { IsCompleted: false })
            CompleteFrameChannels();
    }

    private void CompleteFrameChannels()
    {
        _videoChannel.Writer.TryComplete();
        _audioChannel.Writer.TryComplete();
    }

    /// <summary>自然结束后的定位回跳：帧通道已在 EOS 完成时换一对新通道供回跳后的回调继续写包。</summary>
    /// <returns>此前是否已自然结束（调用方需重新启动 libvlc 播放）。</returns>
    private bool PrepareChannelsForSeek()
    {
        if (Interlocked.Exchange(ref _endSignaled, 0) == 0)
            return false;
        _videoChannel = CreateVideoChannel();
        _audioChannel = CreateAudioChannel();
        return true;
    }
}
