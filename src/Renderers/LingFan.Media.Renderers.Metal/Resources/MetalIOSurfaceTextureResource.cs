using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Metal IOSurface 导入纹理资源：把解码侧 IOSurface 经 <c>CVMetalTextureCache</c> 零拷贝映射为
/// MTLTexture（NV12 双平面 / BGRA 单平面），实现 <see cref="IGpuTextureResource"/> 供上屏与回读消费。
/// </summary>
/// <remarks>
/// <para><b>零拷贝语义</b>：MTLTexture 直接引用 IOSurface 的存储（无像素拷贝）；
/// 本资源另对 IOSurface <c>CFRetain</c> 取得独立引用——即使解码侧 CVPixelBuffer 已归还池，
/// GPU 采样期间存储仍有效（IOSurface 引用计数保证）。</para>
/// <para><b>平面映射</b>：NV12 -> 平面0 R8Unorm（Y）+ 平面1 RG8Unorm（CbCr 交错）；
/// BGRA32 -> 平面0 BGRA8Unorm。<see cref="NativeTextureHandle"/> 返回 Y/主平面纹理；
/// <see cref="ChromaTextureHandle"/> 供 NV12 色度平面采样（非 NV12 为 Zero）。</para>
/// <para><b>回读</b>：<see cref="ReadbackToCpu"/> 经 blit 到共享存储中转纹理后 CPU 读取；
/// NV12 以 BT.601 video-range 整数近似转 BGRA（诊断口径，与探针家族一致，不作色彩基准）。</para>
/// <para><b>生命周期</b>：Dispose 释放两个 CVMetalTexture 包装、MTLTexture 引用与 IOSurface 引用；
/// 纹理解包在构造内完成，构造失败即抛（调用方回落软解）。</para>
/// <para><b>AOT 兼容</b>：sealed 类，零反射；全部经 Apple.Shared [LibraryImport] 绑定。</para>
/// </remarks>
public sealed class MetalIOSurfaceTextureResource : IGpuTextureResource
{
    private readonly nint _ioSurface;      // 自有 +1（CFRetain）
    private readonly nint _pixelBuffer;    // 自有 +1（由 IOSurface 包装出的 CVPixelBuffer，CVMetalTextureCache 的源图像）
    private readonly nint _cvTexY;         // CVMetalTextureRef 平面0（+1）
    private readonly nint _cvTexUv;        // CVMetalTextureRef 平面1（+1；单平面为 Zero）
    private readonly nint _texY;           // MTLTexture* 平面0（objc_retain +1）
    private readonly nint _texUv;          // MTLTexture* 平面1（+1；单平面为 Zero）
    private readonly nint _device;         // 借入（生产者持有，不释放）
    private readonly nint _queue;          // 借入（生产者持有，不释放；回读命令提交用）
    private readonly IDisposable? _lifetimeOwner; // 帧存储钉扎所有者（解码池缓冲；随本资源释放）
    private bool _disposed;

    /// <summary>自报 GPU API：Metal（IOSurface 经 CVMetalTexture 导入后的 MTLTexture）。</summary>
    public GPUApiType ApiType => GPUApiType.Metal;

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <inheritdoc/>
    public IntPtr NativeTextureHandle => _texY;

    /// <inheritdoc/>
    public int SubresourceIndex => 0;

    /// <summary>NV12 色度平面纹理（MTLTexture*，RG8Unorm）；非 NV12 为 <see cref="nint.Zero"/>。</summary>
    public nint ChromaTextureHandle => _texUv;

    /// <summary>构造并导入 IOSurface 为 Metal 纹理（零拷贝）；任一步失败抛异常并回收已得引用。</summary>
    /// <remarks>
    /// <c>CVMetalTextureCacheCreateTextureFromImage</c> 的 sourceImage 参数必须是 CVImageBuffer（CVPixelBuffer），
    /// 不能直接传 IOSurfaceRef；本构造先用 <c>CVPixelBufferCreateWithIOSurface</c> 把 IOSurface 包装成
    /// CVPixelBuffer（不复制像素存储），再按平面建纹理。
    /// </remarks>
    /// <param name="device">MTLDevice*（借入）。</param>
    /// <param name="queue">MTLCommandQueue*（借入，回读命令提交用）。</param>
    /// <param name="cache">CVMetalTextureCacheRef（借入，生产者持有）。</param>
    /// <param name="ioSurface">IOSurfaceRef（借入；本资源自行 CFRetain）。</param>
    /// <param name="width">帧宽（像素）。</param>
    /// <param name="height">帧高（像素）。</param>
    /// <param name="format">像素格式（NV12 或 BGRA32）。</param>
    /// <param name="lifetimeOwner">帧存储钉扎所有者（可空；本资源 Dispose 时一并释放）。</param>
    /// <exception cref="NotSupportedException">格式不支持。</exception>
    /// <exception cref="InvalidOperationException">IOSurface 包装或纹理创建失败（调用方回落软解）。</exception>
    public MetalIOSurfaceTextureResource(nint device, nint queue, nint cache, nint ioSurface,
        int width, int height, PixelFormat format, IDisposable? lifetimeOwner = null)
    {
        if (format is not (PixelFormat.NV12 or PixelFormat.BGRA32))
            throw new NotSupportedException($"Metal IOSurface 导入仅支持 NV12 / BGRA32，收到 {format}。");
        _device = device;
        _queue = queue;
        _lifetimeOwner = lifetimeOwner;
        _ioSurface = AppleRuntime.CFRetain(ioSurface);
        Width = width;
        Height = height;
        Format = format;
        try
        {
            int wrapSt = AppleRuntime.CVPixelBufferCreateWithIOSurface(
                nint.Zero, _ioSurface, nint.Zero, out _pixelBuffer);
            if (wrapSt != AppleRuntime.noErr || _pixelBuffer == nint.Zero)
                throw new InvalidOperationException(
                    $"CVPixelBufferCreateWithIOSurface 失败 (status={wrapSt})，无法把 IOSurface 包装为 CVPixelBuffer。");

            if (format == PixelFormat.NV12)
            {
                _cvTexY = CreatePlane(cache, _pixelBuffer, MetalConstants.R8Unorm, width, height, 0);
                _cvTexUv = CreatePlane(cache, _pixelBuffer, MetalConstants.RG8Unorm, (width + 1) / 2, (height + 1) / 2, 1);
            }
            else
            {
                _cvTexY = CreatePlane(cache, _pixelBuffer, MetalConstants.BGRA8Unorm, width, height, 0);
                _cvTexUv = nint.Zero;
            }
            _texY = AppleRuntime.objc_retain(AppleRuntime.CVMetalTextureGetTexture(_cvTexY));
            _texUv = _cvTexUv != nint.Zero
                ? AppleRuntime.objc_retain(AppleRuntime.CVMetalTextureGetTexture(_cvTexUv))
                : nint.Zero;
            if (_texY == nint.Zero || (format == PixelFormat.NV12 && _texUv == nint.Zero))
                throw new InvalidOperationException("CVMetalTextureGetTexture 返回 null（IOSurface 与设备不兼容或格式不支持）。");
        }
        catch
        {
            ReleaseAll();
            _lifetimeOwner?.Dispose();
            throw;
        }
    }

    private static nint CreatePlane(nint cache, nint pixelBuffer, nuint pixelFormat, int w, int h, nuint plane)
    {
        // allocator 必须是默认分配器：CoreVideo 内部用该分配器创建映射元数据，
        // 传 kCFAllocatorNull 会使内部字典插入收到 NULL 并中止进程。
        int st = AppleRuntime.CVMetalTextureCacheCreateTextureFromImage(
            nint.Zero, cache, pixelBuffer, nint.Zero,
            pixelFormat, (nuint)w, (nuint)h, plane, out nint cvTex);
        if (st != AppleRuntime.noErr || cvTex == nint.Zero)
            throw new InvalidOperationException($"CVMetalTextureCacheCreateTextureFromImage 失败 (status={st}, plane={plane})。");
        return cvTex;
    }

    /// <summary>
    /// 拷贝本帧资源：经 CPU 回读产出副本（BGRA32）。设备侧 blit 待 Apple GPU 端点实装；回读失败自报不支持。
    /// </summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed) return false;
        try
        {
            var rb = ReadbackToCpu();
            copy = new SoftwareFrameResource(rb.Width, rb.Height, PixelFormat.BGRA32, rb.Data, rb.Stride, rb);
            return true;
        }
        catch (Exception)
        {
            copy = null;
            return false;
        }
    }

    /// <inheritdoc/>
    public GpuTextureReadback ReadbackToCpu()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Format == PixelFormat.NV12 ? ReadbackNv12() : ReadbackBgra();
    }

    private GpuTextureReadback ReadbackBgra()
    {
        int w = Width, h = Height;
        var data = new byte[w * h * 4];
        BlitToCpuBuffer(_texY, w, h, 4, data);
        return new GpuTextureReadback(w, h, PixelFormat.BGRA32, data, w * 4);
    }

    private unsafe GpuTextureReadback ReadbackNv12()
    {
        int w = Width, h = Height;
        int uvW = (w + 1) / 2, uvH = (h + 1) / 2;
        var yData = new byte[w * h];
        var uvData = new byte[uvW * uvH * 2];
        BlitToCpuBuffer(_texY, w, h, 1, yData);
        BlitToCpuBuffer(_texUv, uvW, uvH, 2, uvData);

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

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseAll();
    }

    private void ReleaseAll()
    {
        if (_texUv != nint.Zero) AppleRuntime.objc_release(_texUv);
        if (_texY != nint.Zero) AppleRuntime.objc_release(_texY);
        if (_cvTexUv != nint.Zero) AppleRuntime.CFRelease(_cvTexUv);
        if (_cvTexY != nint.Zero) AppleRuntime.CFRelease(_cvTexY);
        if (_pixelBuffer != nint.Zero) AppleRuntime.CFRelease(_pixelBuffer);
        if (_ioSurface != nint.Zero) AppleRuntime.CFRelease(_ioSurface);
        _lifetimeOwner?.Dispose();
    }
}