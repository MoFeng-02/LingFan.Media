using System.Runtime.InteropServices;
using Android.Graphics;
using Android.Media;
using Android.Views;
using LingFan.Media.GPUShare.Android; // AndroidHardwareBufferFrameResource（跨 GPU API 中立帧 DTO，消费方向：Backends->GPUShare.Android）
using LingFan.Media.Backends.MediaCodec.Bridge; // AndroidAhbRgbaBridge（解码侧 GLES/EGL->AHB 桥接，本工程 Bridge/）
using AndroidMediaCodec = Android.Media.MediaCodec;
using PixelFormat = LingFan.Media.Abstractions.PixelFormat;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidVideoDecoder 的生命周期段（EnsureInitialized/DrainAndDispose/DisposeAsync/Dispose/DisposeCore），部分类，由 AndroidVideoDecoder.cs 按职责拆分，编译期等价。
internal sealed partial class AndroidVideoDecoder
{
    private void EnsureInitialized()
    {
        if (!_initialized || _codec is null)
            throw new InvalidOperationException("AndroidVideoDecoder 尚未 Initialize。");
    }

    private static void DrainAndDispose(Queue<MediaPacket> q)
    {
        while (q.Count > 0) q.Dequeue().Dispose();
    }

    private static void DrainAndDispose(Queue<VideoFrame> q)
    {
        while (q.Count > 0) q.Dequeue().Dispose();
    }

    private static void DrainAndDispose(List<VideoFrame> list)
    {
        foreach (var f in list) f.Dispose();
    }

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
        DrainAndDispose(_reorder);
        _reorder.Clear();
        DrainAndDispose(_pendingInput);
        _pendingInput.Clear();
        DrainAndDispose(_pendingFrames);
        _pendingFrames.Clear();
        _pendingInputBytes = 0;
        _bufferedFrameBytes = 0;
        // 先释放编解码器，再释放桥接（Surface 须活得比编解码器久；桥接 Dispose 会一并释放其 Surface/SurfaceTexture）。
        _codec?.Release();
        _codec = null;
        _outputFormat?.Dispose();
        _outputFormat = null;
        // 桥接释放会同时 Dispose 其持有的 Surface/SurfaceTexture，故 _outputSurface 仅置空、不再单独释放。
        _bridge?.Dispose();
        _bridge = null;
        _outputSurface = null;
        _pendingSurfaceTextureFrame = false;
        _useAhbFrames = false;

        // 取帧汇总（确证 DrainOutput 是否被调用、各分支分布；含 AHB 零拷贝与 ByteBuffer 回退）
        if (_drainCalls > 0)
        {
            _logger.LogWarning(
                "[ANDROID-VID] 取帧汇总：drainCalls={Calls} dequeue成功={Dq} tryAgain={Ta} 喂入={Fed} 累计产帧={Frames} 解码器={Name} 硬件={Hw} AHB零拷贝={Ahb}",
                _drainCalls, _drainDequeued, _drainTryAgain, _inputQueued, _framesProduced, _codecName, _hardwareDecoder, _useAhbFrames);
        }
    }
}
