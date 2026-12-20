using LingFan.Media.Abstractions;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

// VLCNativeDemuxer 的暂停透传职责段（部分类，编译期等价）。
// VLC 内部一体化解封装+解码、时钟自走：暂停必须透传到内部播放器，
// 否则暂停期继续解码（视频通道 DropOldest 丢帧）、恢复时时间线跳前。
internal sealed partial class VLCNativeDemuxer : IPausableDemuxer
{
    /// <inheritdoc/>
    public void SetPaused(bool paused)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_opened || _mediaPlayer == IntPtr.Zero)
            return; // 尚未开播：无内部时钟可暂停，开播即按当前态运行

        LibVlcNative.libvlc_media_player_set_pause(_mediaPlayer, paused ? 1 : 0);
    }

    /// <summary>诊断入口：内部播放时钟当前时间（毫秒；未开播 -1）。暂停探针据此断言时钟冻结/恢复。</summary>
    internal long CurrentTimeMs => _mediaPlayer == IntPtr.Zero
        ? -1
        : LibVlcNative.libvlc_media_player_get_time(_mediaPlayer);
}
