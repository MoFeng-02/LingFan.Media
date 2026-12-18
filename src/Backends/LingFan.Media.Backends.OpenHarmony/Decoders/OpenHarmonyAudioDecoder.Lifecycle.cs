using LingFan.Media.Backends.OpenHarmony.Interop;

namespace LingFan.Media.Backends.OpenHarmony.Decoders;

/// <summary>
/// 音频解码器生命周期分部：同步/异步释放与原生资源回收。
/// </summary>
internal sealed unsafe partial class OpenHarmonyAudioDecoder
{
    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeCore();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        DisposeCore();
        return ValueTask.CompletedTask;
    }

    private void DisposeCore()
    {
        // 原生 Stop/Destroy 钉在调度线程；先停调度器再清队列。
        if (_dispatcher is not null)
        {
            if (_codec != nint.Zero)
            {
                _dispatcher.Invoke(() =>
                {
                    OhosAudioCodec.OH_AudioCodec_Stop(_codec);
                    OhosAudioCodec.OH_AudioCodec_Destroy(_codec);
                    _codec = nint.Zero;
                });
            }
            _dispatcher.Dispose();
            _dispatcher = null;
        }
        while (_pendingInput.Count > 0) _pendingInput.Dequeue().Dispose();
        while (_pendingFrames.Count > 0) _pendingFrames.Dequeue().Dispose();
        _initialized = false;
        if (_packetsFed > 0 || _framesProduced > 0)
            _logger.LogInformation("[OHOS-AUD] 汇总：喂入={Fed} 产帧={Frames}", _packetsFed, _framesProduced);
    }
}
