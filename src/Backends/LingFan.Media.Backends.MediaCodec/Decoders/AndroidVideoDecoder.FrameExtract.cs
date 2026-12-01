using System.Runtime.InteropServices;
using Android.Graphics;
using Android.Media;
using Android.Views;
using Java.Nio;
using LingFan.Media.GPUShare.Android; // AndroidHardwareBufferFrameResource（跨 GPU API 中立帧 DTO，消费方向：Backends->GPUShare.Android）
using LingFan.Media.GPUShare.Android.Bridge; // AndroidAhbRgbaBridge（解码侧 GLES/EGL->AHB 桥接，GPUShare.Android android 资产）
using AndroidMediaCodec = Android.Media.MediaCodec;
using PixelFormat = LingFan.Media.Abstractions.PixelFormat;

namespace LingFan.Media.Backends.MediaCodec.Decoders;

// AndroidVideoDecoder 的 FrameExtract 职责段（部分类，由 AndroidVideoDecoder.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Initialize/DecodeAsync/FlushAsync/FeedInput/ReadOutput/DrainOutput/Dispose）在主文件；
// MediaCodec 双路径（Surface/AHB 零拷贝 + ByteBuffer I420）解码。
internal sealed partial class AndroidVideoDecoder
{
    /// <summary>闩取 SurfaceTexture 待处理帧并包装为视频帧（ConvertLatest 跨线程阻塞往返：
    /// GL 线程分配 AHB -> updateTexImage 闩帧 -> 渲染 -> glFinish -> 移交 AHB 引用）。
    /// 失败（GL 异常态）返回 null 并保留 _pendingSurfaceTextureFrame 标志待下轮重试；
    /// 成功则清除标志。pts 取当前 _lastPresentationTimeUs——"先闩后排空"调用序保证其
    /// 恒与闩取帧对应（闩取时不可能已有更新帧渲入）。</summary>
    private VideoFrame? TryLatchSurfaceTextureFrame()
    {
        _logger.LogTrace("[ANDROID-AHB-DEC]  ConvertLatest（等待 GL 线程闩帧）");
        nint ahb = _bridge!.ConvertLatest();
        _logger.LogTrace("[ANDROID-AHB-DEC]  ConvertLatest 返回 ahb={Ahb}", ahb);
        if (ahb == nint.Zero)
        {
            _logger.LogWarning("[ANDROID-AHB-DEC] ConvertLatest 返回 0（GL 异常态），保留待闩帧标志待下轮重试。");
            return null;
        }
        _pendingSurfaceTextureFrame = false;

        int w = _bridge.FrameWidth;
        int h = _bridge.FrameHeight;
        TimeSpan pts = _lastPresentationTimeUs >= 0
            ? TimeSpan.FromTicks(_lastPresentationTimeUs * 10) // us -> ticks（1 tick = 100ns）
            : TimeSpan.Zero;

        // AHB 引用所有权已由桥接移交本帧资源；帧 Dispose 时经 AHardwareBuffer_release 释放，
        // 渲染侧 Vulkan 导入持有独立引用，无悬挂/双释放。
        var resource = new AndroidHardwareBufferFrameResource(ahb, w, h, PixelFormat.RGBA32);
        if ((_framesProduced % LogInterval) == 0)
            _logger.LogTrace("[ANDROID-AHB-DEC] 产帧 #{Count} {W}x{H} {Fmt} pts={Pts:g}",
                _framesProduced, w, h, PixelFormat.RGBA32, pts);
        _framesProduced++;
        _drainDequeued++;
        return new VideoFrame(w, h, PixelFormat.RGBA32, resource, pts, TimeSpan.Zero, false, _colorInfo,
            _rotationDegrees);
    }
}
