using System.Runtime.InteropServices;
using Android.Media;
using Java.Nio;
using AndroidMediaCodec = Android.Media.MediaCodec;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidAudioDecoder 的 生命周期（DisposeAsync/Dispose/DisposeCore） 职责段（部分类，由 AndroidAudioDecoder.cs 按职责拆分，编译期等价）。
// 字段/ctor/Initialize 在主文件。
internal sealed partial class AndroidAudioDecoder
{
    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        DisposeCore();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeCore();
    }

    private void DisposeCore()
    {
        _feedError = null;
        _deferredInput?.Dispose();
        _deferredInput = null;
        while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        _pendingInput.Clear();
        _pendingFrames.Clear();
        _pendingInputBytes = 0;
        _pendingFrameBytes = 0;
        _codec?.Release();
        _codec = null;
    }
}
