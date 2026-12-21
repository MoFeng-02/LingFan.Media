using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

// VLCNativeDemuxer 的 生命周期段（Close/DisposeAsync/Dispose）（部分类，由 VLCNativeDemuxer.cs 按职责拆分，编译期等价）。
internal sealed partial class VLCNativeDemuxer
{
    /// <inheritdoc/>
    public void Close()
    {
        // 无条件回收已取得的资源：OpenAsync 可能在末尾置 _opened 之前就已创建 media/player
        // 甚至开始播放，中途失败/取消时按 _opened 早退会泄漏原生句柄、VLC 继续播放。
        // _opened 仅表达就绪（ReadPacket/Seek 守卫），不门控清理；各资源句柄自带零值守卫，重复 Close 幂等。
        _opened = false;

        // 先退订事件再停止/释放播放器：回调可能仍在 libvlc 线程上运行，退订后不会再有新事件送达。
        DetachPlayerEvents();

        // 取消音频释放线程并等待排空（避免与 VLC 回调并发写通道）。
        // 与 RestartAudioRelease 共用同一把锁：两处的「取消 → 等待 → 释放 → 置空」序列必须互斥。
        lock (_audioReleaseLock)
        {
            StopAudioReleaseLocked();
        }

        if (_mediaPlayer != IntPtr.Zero)
        {
            try { LibVlcNative.libvlc_media_player_stop(_mediaPlayer); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "VLC MediaPlayer 停止异常");
            }
        }

        _videoChannel.Writer.TryComplete();
        _audioChannel.Writer.TryComplete();

        _sourceStream?.Close();

        lock (_videoBufferLock)
        {
            if (_videoBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_videoBuffer);
                _videoBuffer = IntPtr.Zero;
            }
        }

        if (_mediaPlayer != IntPtr.Zero)
        {
            LibVlcNative.libvlc_media_player_release(_mediaPlayer);
            _mediaPlayer = IntPtr.Zero;
        }

        if (_media != IntPtr.Zero)
        {
            LibVlcNative.libvlc_media_release(_media);
            _media = IntPtr.Zero;
        }

        _mediaInput?.Dispose();
        _mediaInput = null;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }
}
