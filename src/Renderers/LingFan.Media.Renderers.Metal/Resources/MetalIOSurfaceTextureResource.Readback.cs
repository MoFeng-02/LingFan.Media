using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Renderers.Metal;

// MetalIOSurfaceTextureResource 的 Readback 职责段（部分类，由主文件按职责拆分，编译期等价）。
// GPU->CPU 回读：blit 到共享存储中转纹理后同步读取；NV12 以 BT.601 video-range 整数近似转 BGRA。
public sealed partial class MetalIOSurfaceTextureResource
{
    private GpuTextureReadback ReadbackBgra()
    {
        int w = Width, h = Height;
        var data = new byte[w * h * 4];
        BlitToCpuBuffer(CpuSourceTexture, w, h, 4, data);
        return new GpuTextureReadback(w, h, PixelFormat.BGRA32, data, w * 4);
    }

    private unsafe GpuTextureReadback ReadbackNv12()
    {
        int w = Width, h = Height;
        int uvW = (w + 1) / 2, uvH = (h + 1) / 2;
        var yData = new byte[w * h];
        var uvData = new byte[uvW * uvH * 2];
        BlitToCpuBuffer(CpuSourceTexture, w, h, 1, yData);
        BlitToCpuBuffer(CpuSourceUvTexture, uvW, uvH, 2, uvData);

        var bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int Y = yData[y * w + x];
                int ci = ((y / 2) * uvW + (x / 2)) * 2;
                int U = uvData[ci], V = uvData[ci + 1];
                int c = Y - 16, d = U - 128, e = V - 128;
                int o = (y * w + x) * 4;
                bgra[o] = Clamp((298 * c + 516 * d + 128) >> 8);      // B（U 分量）
                bgra[o + 1] = Clamp((298 * c - 100 * d - 208 * e + 128) >> 8); // G
                bgra[o + 2] = Clamp((298 * c + 409 * e + 128) >> 8);  // R（V 分量）
                bgra[o + 3] = 255;
            }
        }
        return new GpuTextureReadback(w, h, PixelFormat.BGRA32, bgra, w * 4);
    }

    /// <summary>blit 源纹理到共享存储中转纹理并同步等待后拷贝到托管数组（诊断路径，允许同步等待 GPU）。</summary>
    private unsafe void BlitToCpuBuffer(nint srcTex, int w, int h, int bpp, byte[] dst)
    {
        lock (_deviceLifetime.SyncRoot)
        {
            nint pool = AppleRuntime.objc_autoreleasePoolPush();
            nint staging = nint.Zero, cb = nint.Zero;
            try
            {
                nint desc = AppleRuntime.objc_msgSendTexture2DDescriptor(AppleRuntime.Class("MTLTextureDescriptor"),
                    AppleRuntime.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                    bpp == 1 ? MetalConstants.R8Unorm : bpp == 2 ? MetalConstants.RG8Unorm : MetalConstants.BGRA8Unorm,
                    (nuint)w, (nuint)h, (byte)0);
                AppleRuntime.objc_msgSend(desc, AppleRuntime.Sel("setStorageMode:"), MetalConstants.ResourceStorageModeShared);
                staging = AppleRuntime.objc_msgSend(_device, AppleRuntime.Sel("newTextureWithDescriptor:"), desc);
                if (staging == nint.Zero)
                    throw new InvalidOperationException("回读中转纹理创建失败。");

                cb = AppleRuntime.objc_msgSend(_queue, AppleRuntime.Sel("commandBuffer"));
                if (cb == nint.Zero)
                    throw new InvalidOperationException("回读命令缓冲创建失败。");
                nint blit = AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("blitCommandEncoder"));
                // copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:
                // 结构参数（MTLOrigin/MTLSize 各 24 字节）按值传递。
                var origin = new AppleRuntime.MTLOrigin { X = 0, Y = 0, Z = 0 };
                var size = new AppleRuntime.MTLSize { Width = (nuint)w, Height = (nuint)h, Depth = 1 };
                AppleRuntime.objc_msgSendBlitCopy(blit, AppleRuntime.Sel(
                    "copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:"),
                    srcTex, (nuint)0, (nuint)0, origin, size, staging, (nuint)0, (nuint)0, origin);
                AppleRuntime.objc_msgSend(blit, AppleRuntime.Sel("endEncoding"));
                AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("commit"));
                AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("waitUntilCompleted")); // 诊断回读：同步等待属明确口径（非热路径）

                fixed (byte* p = dst)
                {
                    var region = new AppleRuntime.MTLRegion
                    {
                        X = 0, Y = 0, Z = 0,
                        Width = (nuint)w, Height = (nuint)h, Depth = 1,
                    };
                    AppleRuntime.objc_msgSendGetBytes(staging, AppleRuntime.Sel("getBytes:bytesPerRow:fromRegion:mipmapLevel:"),
                        (nint)p, (nuint)(w * bpp), region, (nuint)0);
                }
            }
            finally
            {
                // cb 返回 autoreleased 对象（由本方法池回收）；staging 由 newTextureWithDescriptor 返回 +1，须手工释放。
                if (staging != nint.Zero) AppleRuntime.objc_release(staging);
                AppleRuntime.objc_autoreleasePoolPop(pool);
            }

        }
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
