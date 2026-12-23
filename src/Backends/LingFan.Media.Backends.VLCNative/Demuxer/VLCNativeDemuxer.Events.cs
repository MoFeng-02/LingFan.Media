using System.Runtime.InteropServices;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

// VLCNativeDemuxer 的播放器事件段：订阅 libvlc EndReached / EncounteredError，按事件类型区分
// 自然结束（ReadPacketAsync 返回 null）与播放错误（登记错误状态，通道排空后抛出异常），
// 并在定位回跳时清除结束/错误状态、重建可写入的新通道。
internal sealed partial class VLCNativeDemuxer
{
    // 终止状态位：已登记终止（EndReached 或 EncounteredError），通道将被完成。
    private const int TerminationSignaled = 1;
    // 终止状态位：已登记 EncounteredError，通道排空后读取必须抛出异常。
    private const int TerminationError = 2;

    // 事件管理器句柄：订阅后非零，Close 退订并置零。
    private nint _eventManager;
    // 终止状态位组合：0=未终止，TerminationSignaled=正常结束，TerminationSignaled|TerminationError=播放错误；
    // 定位回跳清零。
    private int _terminationState;

    /// <summary>订阅 libvlc 播放器事件（在 <see cref="StartPlayback"/> 创建播放器后调用）。</summary>
    private void AttachPlayerEvents(nint mediaPlayer)
    {
        nint manager = LibVlcNative.libvlc_media_player_event_manager(mediaPlayer);
        if (manager == IntPtr.Zero)
        {
            _logger.LogWarning("libvlc_media_player_event_manager 返回空句柄，无法订阅播放结束/错误事件");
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
    /// libvlc 事件回调（libvlc 内部线程）：从 libvlc_event_t 头部读取事件类型，只登记结束或错误状态
    /// 并触发通道完成；不得调用任何 libvlc 控制函数（回调内 stop/release 会重入死锁），
    /// 异常不得穿透原生边界。
    /// </summary>
    internal void OnMediaPlayerEvent(IntPtr args, IntPtr userData)
    {
        _ = userData;
        try
        {
            if (args == IntPtr.Zero)
            {
                _logger.LogWarning("libvlc 播放器事件参数为空，忽略该事件");
                return;
            }
            int eventType = Marshal.ReadInt32(args);
            switch (eventType)
            {
                case LibVlcTypes.EventMediaPlayerEndReached:
                    SignalPlaybackTermination(error: false);
                    break;
                case LibVlcTypes.EventMediaPlayerEncounteredError:
                    SignalPlaybackTermination(error: true);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "VLC 播放器事件处理异常");
        }
    }

    /// <summary>
    /// 登记播放终止并完成帧通道；有音频释放线程运行时由其排空抖动缓冲后再完成。
    /// 错误位与终止位一次原子置位，读取方不会把播放错误漏判为正常结束。
    /// </summary>
    private void SignalPlaybackTermination(bool error)
    {
        int bits = error ? TerminationSignaled | TerminationError : TerminationSignaled;
        int previous = Interlocked.Or(ref _terminationState, bits);
        if (error && (previous & TerminationError) == 0)
            _logger.LogWarning("libvlc 报告播放错误（EncounteredError），读取链路将在排空已缓冲帧后抛出异常");
        if ((previous & TerminationSignaled) != 0)
            return;
        // 音频释放线程还在跑：它收到结束标志后把抖动缓冲中已到达的 PCM 全部送入通道再完成两通道，
        // 避免 VLC 提前宣告 EndReached/EncounteredError（amem 回调即时返回）时截断尚未转交的音频。
        if (_audioReleaseTask is not { IsCompleted: false })
            CompleteFrameChannels();
    }

    private void CompleteFrameChannels()
    {
        _videoChannel.Writer.TryComplete();
        _audioChannel.Writer.TryComplete();
    }

    /// <summary>
    /// 定位回跳：清除结束/错误状态；此前已登记终止时关闭旧通道并换一对新通道供回跳后的回调继续写包。
    /// </summary>
    /// <returns>此前是否已登记结束或错误（调用方需重新启动 libvlc 播放）。</returns>
    internal bool PrepareChannelsForSeek()
    {
        int previous = Interlocked.Exchange(ref _terminationState, 0);
        if ((previous & TerminationSignaled) == 0)
            return false;
        // 旧通道可能只登记了终止而尚未被音频释放线程完成；换通道前先关闭旧通道，
        // 让仍在等待旧通道的读取方及时退出，不在已废弃的通道上永久挂起。
        CompleteFrameChannels();
        _videoChannel = CreateVideoChannel();
        _audioChannel = CreateAudioChannel();
        return true;
    }
}
