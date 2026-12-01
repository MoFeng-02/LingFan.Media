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
        if (!_opened) return;
        _opened = false;

        // 取消音频释放线程并等待排空（避免与 VLC 回调并发写通道）
        try { _audioReleaseCts?.Cancel(); } catch { }
        try { _audioReleaseTask?.Wait(TimeSpan.FromMilliseconds(AudioReleaseDrainTimeoutMs)); } catch { }
        try { _audioReleaseCts?.Dispose(); } catch { }
        _audioReleaseCts = null;
        _audioReleaseTask = null;
        while (_audioJitter.TryDequeue(out var p)) p.Dispose();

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

        if (_videoBuffer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_videoBuffer);
            _videoBuffer = IntPtr.Zero;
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
