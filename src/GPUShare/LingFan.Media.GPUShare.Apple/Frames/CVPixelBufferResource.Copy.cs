using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.GPUShare.Apple;

/// <summary>CVPixelBuffer 独立副本：保留原始像素格式，不与解码池共享存储。</summary>
public sealed unsafe partial class CVPixelBufferResource
{
    /// <summary>创建同尺寸同格式的 CVPixelBuffer，并在 CPU 锁定期间逐行复制全部平面。</summary>
    /// <param name="copy">独立副本资源；失败时为 null。</param>
    /// <returns>成功创建独立副本时返回 true，否则返回 false。</returns>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed || _pixelBuffer == nint.Zero) return false;
        uint format = AppleRuntime.CVPixelBufferGetPixelFormatType(_pixelBuffer);
        if (format != AppleRuntime.kCVPixelFormatType_32BGRA &&
            format != AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange &&
            format != AppleRuntime.kCVPixelFormatType_420YpCbCr8BiPlanarFullRange)
            return false;

        nint attributes = AppleAvFoundation.CreatePixelBufferAttributes(format, iosurface: true);
        nint destination = nint.Zero;
        try
        {
            if (AppleRuntime.CVPixelBufferCreate(nint.Zero, (nuint)Width, (nuint)Height,
                format, attributes, &destination) != AppleRuntime.noErr || destination == nint.Zero)
                return false;
            if (!CopyPixels(destination, format)) return false;
            copy = new CVPixelBufferResource(destination, Width, Height, Format);
            return true;
        }
        finally
        {
            if (copy is null && destination != nint.Zero) AppleRuntime.CFRelease(destination);
            AppleRuntime.CFRelease(attributes);
        }
    }

    private bool CopyPixels(nint destination, uint format)
    {
        if (AppleRuntime.CVPixelBufferLockBaseAddress(_pixelBuffer,
            (nuint)AppleRuntime.kCVPixelBufferLock_ReadOnly) != AppleRuntime.noErr)
            return false;
        bool destinationLocked = false;
        try
        {
            if (AppleRuntime.CVPixelBufferLockBaseAddress(destination, 0) != AppleRuntime.noErr)
                return false;
            destinationLocked = true;
            if (format == AppleRuntime.kCVPixelFormatType_32BGRA)
            {
                int rowBytes = Width * 4;
                CopyPlane(AppleRuntime.CVPixelBufferGetBaseAddress(_pixelBuffer),
                    AppleRuntime.CVPixelBufferGetBaseAddress(destination),
                    (int)AppleRuntime.CVPixelBufferGetBytesPerRow(_pixelBuffer),
                    (int)AppleRuntime.CVPixelBufferGetBytesPerRow(destination), Height, rowBytes);
            }
            else
            {
                CopyPlane(AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(_pixelBuffer, 0),
                    AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(destination, 0),
                    (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(_pixelBuffer, 0),
                    (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(destination, 0), Height, Width);
                CopyPlane(AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(_pixelBuffer, 1),
                    AppleRuntime.CVPixelBufferGetBaseAddressOfPlane(destination, 1),
                    (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(_pixelBuffer, 1),
                    (int)AppleRuntime.CVPixelBufferGetBytesPerRowOfPlane(destination, 1),
                    (Height + 1) / 2, (Width + 1) & ~1);
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (destinationLocked) AppleRuntime.CVPixelBufferUnlockBaseAddress(destination, 0);
            AppleRuntime.CVPixelBufferUnlockBaseAddress(_pixelBuffer,
                (nuint)AppleRuntime.kCVPixelBufferLock_ReadOnly);
        }
    }

    private static void CopyPlane(nint source, nint destination, int sourceStride, int destinationStride,
        int height, int rowBytes)
    {
        if (source == nint.Zero || destination == nint.Zero || sourceStride < rowBytes || destinationStride < rowBytes)
            throw new InvalidOperationException("CVPixelBuffer 平面布局不足以复制。");
        for (int row = 0; row < height; row++)
            new ReadOnlySpan<byte>((void*)(source + row * sourceStride), rowBytes)
                .CopyTo(new Span<byte>((void*)(destination + row * destinationStride), rowBytes));
    }
}
