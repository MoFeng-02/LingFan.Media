using System.IO;
using System.Runtime.InteropServices;
using LingFan.Media.Backends.FFmpeg.Interop;
using LingFan.Media.Backends.FFmpeg.SafeHandles;

namespace LingFan.Media.Backends.FFmpeg.Demuxer;

// FFmpegDemuxer 的生命周期职责段（部分类，由 FFmpegDemuxer.cs 按职责拆分，编译期等价）。
// Close/Dispose/DisposeAsync 在此；字段/ctor/异步壳在主文件。
internal sealed partial class FFmpegDemuxer
{
    /// <inheritdoc/>
    public void Close()
    {
        if (!_opened) return;
        _opened = false;

        // 必须先释放 AVFormatContext（avformat_close_input 会访问 pb 但因 CUSTOM_IO 不会释放它），
        // 再清理 AVIO 资源。顺序反了会导致 use-after-free。
        _formatContextHandle?.Dispose();
        _formatContextHandle = null;
        CleanupAVIO();
    }

    /// <inheritdoc/>
    /// <remarks>接口契约：原生释放为快速同步操作，返回 <see cref="ValueTask.CompletedTask"/>。</remarks>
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
