using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Renderers.Metal;

// 独立 Metal 纹理复制：同一命令缓冲复制所有平面并等待完成。
public sealed partial class MetalIOSurfaceTextureResource
{
    private nint _standaloneTexture;
    private nint _standaloneUvTexture;

    internal bool TryCopyOnDevice(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed || _texY == nint.Zero) return false;
        lock (_deviceLifetime.SyncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_device == nint.Zero || _queue == nint.Zero) return false;
            nint pool = AppleRuntime.objc_autoreleasePoolPush();
            nint destinationY = nint.Zero, destinationUv = nint.Zero;
            MetalIOSurfaceTextureResource? result = null;
            try
            {
                bool nv12 = Format == PixelFormat.NV12;
                destinationY = CreateDestination(nv12 ? MetalConstants.R8Unorm : MetalConstants.BGRA8Unorm,
                    Width, Height);
                if (nv12)
                    destinationUv = CreateDestination(MetalConstants.RG8Unorm, (Width + 1) / 2, (Height + 1) / 2);
                nint command = AppleRuntime.objc_msgSend(_queue, AppleRuntime.Sel("commandBuffer"));
                nint blit = command == nint.Zero ? nint.Zero
                    : AppleRuntime.objc_msgSend(command, AppleRuntime.Sel("blitCommandEncoder"));
                if (blit == nint.Zero)
                    throw new InvalidOperationException("Metal 设备侧复制命令编码器创建失败。");
                CopyTexture(blit, _texY, destinationY, Width, Height);
                if (nv12)
                    CopyTexture(blit, _texUv, destinationUv, (Width + 1) / 2, (Height + 1) / 2);
                AppleRuntime.objc_msgSend(blit, AppleRuntime.Sel("endEncoding"));
                AppleRuntime.objc_msgSend(command, AppleRuntime.Sel("commit"));
                AppleRuntime.objc_msgSend(command, AppleRuntime.Sel("waitUntilCompleted"));
                result = new MetalIOSurfaceTextureResource(_deviceLifetime, destinationY, destinationUv,
                    _device, _queue, Width, Height, Format);
                copy = result;
                return true;
            }
            catch (Exception)
            {
                if (result is null)
                {
                    if (destinationY != nint.Zero) AppleRuntime.objc_release(destinationY);
                    if (destinationUv != nint.Zero) AppleRuntime.objc_release(destinationUv);
                }
                else result.Dispose();
                copy = null;
                return false;
            }
            finally
            {
                AppleRuntime.objc_autoreleasePoolPop(pool);
            }
        }
    }

    private nint CreateDestination(nuint format, int width, int height)
    {
        nint descriptor = AppleRuntime.objc_msgSendTexture2DDescriptor(
            AppleRuntime.Class("MTLTextureDescriptor"),
            AppleRuntime.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
            format, (nuint)width, (nuint)height, 0);
        nint destination = AppleRuntime.objc_msgSend(_device,
            AppleRuntime.Sel("newTextureWithDescriptor:"), descriptor);
        if (destination == nint.Zero)
            throw new InvalidOperationException("Metal 设备侧复制目标纹理创建失败。");
        return destination;
    }

    private static void CopyTexture(nint blit, nint source, nint destination, int width, int height)
    {
        var origin = new AppleRuntime.MTLOrigin();
        var size = new AppleRuntime.MTLSize
        {
            Width = (nuint)width,
            Height = (nuint)height,
            Depth = 1,
        };
        AppleRuntime.objc_msgSendBlitCopy(blit, AppleRuntime.Sel(
            "copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:"),
            source, 0, 0, origin, size, destination, 0, 0, origin);
    }

    private nint CpuSourceTexture => _standaloneTexture != nint.Zero ? _standaloneTexture : _texY;

    private nint CpuSourceUvTexture => _standaloneTexture != nint.Zero ? _standaloneUvTexture : _texUv;
}
