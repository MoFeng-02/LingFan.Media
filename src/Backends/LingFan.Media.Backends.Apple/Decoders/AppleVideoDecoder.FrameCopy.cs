using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Backends.Apple.Decoders;

/// <summary>
/// 出帧拷贝分部：CVPixelBuffer 的零拷贝 IOSurface 导入与软件帧拷贝。
/// </summary>
internal sealed unsafe partial class AppleVideoDecoder
{
    /// <summary>
    /// 零拷贝出帧：retain CVPixelBuffer -> 中立帧资源钉扎 -> 经 IGpuFrameProducer 导入 IOSurface。
    /// 任一步失败返回 null（调用方回落软拷贝）；失败路径已得引用在此回收，不泄漏。
    /// </summary>
    private VideoFrame? TryZeroCopyFrame(nint imageBuffer, TimeSpan pts, TimeSpan dur, bool key)
    {
        nint ioSurface = AppleRuntime.CVPixelBufferGetIOSurface(imageBuffer);
        if (ioSurface == nint.Zero) return null; // 非 IOSurface-backed（属性字典未生效等），回落

        uint fmt = AppleRuntime.CVPixelBufferGetPixelFormatType(imageBuffer);
        PixelFormat pf = fmt switch
        {
            _ when fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
                || fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarFullRange => PixelFormat.NV12,
            _ when fmt == AppleRuntime.kCVPixelFormatType_32BGRA => PixelFormat.BGRA32,
            _ => PixelFormat.YUV420P, // 未知格式：让软拷贝路径处理/丢弃
        };
        if (pf == PixelFormat.YUV420P) return null;

        int w = (int)AppleRuntime.CVPixelBufferGetWidth(imageBuffer);
        int h = (int)AppleRuntime.CVPixelBufferGetHeight(imageBuffer);

        // retain 取得自有 +1（session 回调引用仅回调期间有效；帧要活到管线消费完）
        nint retained = AppleRuntime.CFRetain(imageBuffer);
        var owner = new GPUShare.Apple.CVPixelBufferResource(retained, w, h, pf);

        var source = new GpuFrameImportSource
        {
            Kind = GpuFrameImportKind.IOSurface,
            Handle = ioSurface,
            Width = w,
            Height = h,
            Format = pf,
            LifetimeOwner = owner, // 所有权转移给生产者：失败其释放，成功挂接纹理寿命
        };
        if (_gpuProducer!.TryImport(source, out var gpuTex) && gpuTex is not null)
        {
            return new VideoFrame(w, h, pf, gpuTex, pts, dur, key);
        }

        // TryImport 失败契约：生产者已释放 LifetimeOwner，此处不得再释放
        return null;
    }

    private VideoFrame? CopyToSoftwareFrame(nint imageBuffer, TimeSpan pts, TimeSpan dur, bool key)
    {
        uint fmt = AppleRuntime.CVPixelBufferGetPixelFormatType(imageBuffer);
        int w = (int)AppleRuntime.CVPixelBufferGetWidth(imageBuffer);
        int h = (int)AppleRuntime.CVPixelBufferGetHeight(imageBuffer);

        // 诊断档 READONLY=1：只读锁（允许共享读，走不同 CV 内部路径）；解锁标志须与锁定一致
        nuint lockFlags = s_diagReadOnly ? (nuint)AppleRuntime.kCVPixelBufferLock_ReadOnly : 0u;
        int lockSt = AppleRuntime.CVPixelBufferLockBaseAddress(imageBuffer, lockFlags);
        if (lockSt != AppleRuntime.noErr)
        {
            return null;
        }
        try
        {
            if (fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange
                || fmt == AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarFullRange)
            {
                int yStride = (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(imageBuffer, 0);
                int uvStride = (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(imageBuffer, 1);
                nint yPtr = AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(imageBuffer, 0);
                nint uvPtr = AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(imageBuffer, 1);

                int ySize = w * h;
                int uvSize = w * h / 2;
                var res = new SoftwareFrameResource(w, h, PixelFormat.NV12, ySize + uvSize);
                Span<byte> dst = res.Data.Span;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>((void*)(yPtr + r * yStride), w).CopyTo(dst.Slice(r * w, w));
                for (int r = 0; r < h / 2; r++)
                    new ReadOnlySpan<byte>((void*)(uvPtr + r * uvStride), w).CopyTo(dst.Slice(ySize + r * w, w));

                return new VideoFrame(w, h, PixelFormat.NV12, res, pts, dur, key);
            }

            if (fmt == AppleRuntime.kCVPixelFormatType_32BGRA)
            {
                int stride = (int)AppleRuntime.CVPixelBufferGetBytesPerRow(imageBuffer);
                nint basePtr = AppleRuntime.CVPixelBufferGetBaseAddress(imageBuffer);
                int size = w * h * 4;
                var res = new SoftwareFrameResource(w, h, PixelFormat.BGRA32, size);
                Span<byte> dst = res.Data.Span;
                for (int r = 0; r < h; r++)
                    new ReadOnlySpan<byte>((void*)(basePtr + r * stride), w * 4).CopyTo(dst.Slice(r * w * 4, w * 4));

                return new VideoFrame(w, h, PixelFormat.BGRA32, res, pts, dur, key);
            }

            _logger.LogWarning("[APPLE-VID] 不支持的 CVPixelBuffer 像素格式 0x{Format:X}，丢弃帧", fmt);
            return null;
        }
        finally
        {
            AppleRuntime.CVPixelBufferUnlockBaseAddress(imageBuffer, lockFlags);
        }
    }
}
