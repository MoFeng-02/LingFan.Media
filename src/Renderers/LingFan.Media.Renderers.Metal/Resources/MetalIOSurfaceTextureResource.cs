using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using LingFan.Media.Renderers.Shared;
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
/// <para><b>生命周期</b>：计数归零时释放两个 CVMetalTexture 包装、MTLTexture 引用与 IOSurface 引用；
/// 纹理解包在构造内完成，构造失败即抛（调用方回落软解）。</para>
/// <para><b>引用计数</b>：实现 <see cref="IShareableFrameResource"/>——托管原子计数门控底层释放：
/// 创建持有一份，TryRetain 加一、Release 减一，归零才释放全部原生引用与源缓冲钉扎。
/// 下游（AI 推理 / 特效 / 分析）可 Retain/Clone 跨回调零拷贝持有，最后一份释放才真正归还。</para>
/// <para><b>AOT 兼容</b>：sealed 类，零反射；全部经 Apple.Shared [LibraryImport] 绑定。</para>
/// </remarks>
public sealed partial class MetalIOSurfaceTextureResource : IGpuTextureResource, IShareableFrameResource
{
    private readonly SharedResourceLifetime _deviceLifetime;
    private readonly nint _ioSurface;      // 自有 +1（CFRetain）
    private readonly nint _pixelBuffer;    // 自有 +1（由 IOSurface 包装出的 CVPixelBuffer，CVMetalTextureCache 的源图像）
    private readonly nint _cvTexY;         // CVMetalTextureRef 平面0（+1）
    private readonly nint _cvTexUv;        // CVMetalTextureRef 平面1（+1；单平面为 Zero）
    private readonly nint _texY;           // MTLTexture* 平面0（objc_retain +1）
    private readonly nint _texUv;          // MTLTexture* 平面1（+1；单平面为 Zero）
    private readonly nint _device;         // 借入（生产者持有，不释放）
    private readonly nint _queue;          // 借入（生产者持有，不释放；回读命令提交用）
    private readonly IDisposable? _lifetimeOwner; // 帧存储钉扎所有者（解码池缓冲；随本资源释放）
    private int _refCount = 1;
    private int _deviceLeaseTaken;
    private Action? _onLastRelease;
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
    public IntPtr NativeTextureHandle => _disposed ? nint.Zero : _texY;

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
    /// <param name="deviceLifetime">共享设备租约，保持回读所需的设备与命令队列有效。</param>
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
    internal MetalIOSurfaceTextureResource(SharedResourceLifetime deviceLifetime, nint device, nint queue, nint cache, nint ioSurface,
        int width, int height, PixelFormat format, IDisposable? lifetimeOwner = null)
    {
        if (format is not (PixelFormat.NV12 or PixelFormat.BGRA32))
            throw new NotSupportedException($"Metal IOSurface 导入仅支持 NV12 / BGRA32，收到 {format}。");
        _deviceLifetime = deviceLifetime;
        _deviceLifetime.Retain();
        _deviceLeaseTaken = 1;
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
            // 构造失败只释放自己取得的原生引用；LifetimeOwner 统一归生产者失败出口释放
            // （IGpuFrameProducer 所有权契约），此处再释放会与生产者责任重叠造成多次 Dispose。
            ReleaseNativeHandles();
            throw;
        }
    }

    /// <summary>包装独立设备侧复制得到的纹理，并接管两个平面的纹理引用。</summary>
    /// <param name="deviceLifetime">共享设备与队列租约。</param>
    /// <param name="texture">独立主平面 MTLTexture 引用。</param>
    /// <param name="uvTexture">独立色度平面 MTLTexture 引用；BGRA 为零。</param>
    /// <param name="device">用于后续回读的 MTLDevice 引用，由共享租约保活。</param>
    /// <param name="queue">用于后续回读的 MTLCommandQueue 引用，由共享租约保活。</param>
    /// <param name="width">纹理宽度。</param>
    /// <param name="height">纹理高度。</param>
    /// <param name="format">纹理像素格式。</param>
    private MetalIOSurfaceTextureResource(SharedResourceLifetime deviceLifetime, nint texture, nint uvTexture,
        nint device, nint queue, int width, int height, PixelFormat format)
    {
        _deviceLifetime = deviceLifetime;
        _deviceLifetime.Retain();
        _deviceLeaseTaken = 1;
        _texY = texture;
        _texUv = uvTexture;
        _device = device;
        _queue = queue;
        _standaloneTexture = texture;
        _standaloneUvTexture = uvTexture;
        Width = width;
        Height = height;
        Format = format;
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
    /// 优先使用 Metal blit 命令复制到独立纹理；设备不可用时回退 CPU 回读。
    /// </summary>
    /// <param name="copy">独立副本资源；失败时为 null。</param>
    /// <returns>成功创建独立副本时返回 true，否则返回 false。</returns>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed) return false;
        try
        {
            if (TryCopyOnDevice(out copy) && copy is not null)
                return true;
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

    /// <summary>当前引用计数（1=仅创建者；&gt;1=存在共享引用；0=已释放）。</summary>
    public int RefCount => System.Threading.Volatile.Read(ref _refCount);

    /// <summary>增加一份共享引用（原子）。已释放返回 false。</summary>
    public bool TryRetain()
    {
        int cur;
        do
        {
            cur = System.Threading.Volatile.Read(ref _refCount);
            if (cur <= 0) return false;
        } while (System.Threading.Interlocked.CompareExchange(ref _refCount, cur + 1, cur) != cur);
        return true;
    }

    /// <summary>释放一份引用（原子）。归零才释放全部原生引用并触发归零续体。</summary>
    public bool Release()
    {
        int cur;
        do
        {
            cur = System.Threading.Volatile.Read(ref _refCount);
            if (cur <= 0) return false;
        } while (System.Threading.Interlocked.CompareExchange(ref _refCount, cur - 1, cur) != cur);
        if (cur - 1 == 0) ReleaseUnderlying();
        return true;
    }

    /// <inheritdoc/>
    public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;

    /// <inheritdoc/>
    /// <remarks>释放创建者那份引用（等价 <see cref="Release"/>；归零才释放底层）。</remarks>
    public void Dispose() => Release();

    private void ReleaseUnderlying()
    {
        _disposed = true;
        ReleaseAll();
        _onLastRelease?.Invoke();
    }

    private void ReleaseAll()
    {
        ReleaseNativeHandles();
        _lifetimeOwner?.Dispose();
    }

    private void ReleaseNativeHandles()
    {
        if (Interlocked.Exchange(ref _deviceLeaseTaken, 0) != 0)
        {
            lock (_deviceLifetime.SyncRoot)
            {
                if (_texUv != nint.Zero) AppleRuntime.objc_release(_texUv);
                if (_texY != nint.Zero) AppleRuntime.objc_release(_texY);
                if (_cvTexUv != nint.Zero) AppleRuntime.CFRelease(_cvTexUv);
                if (_cvTexY != nint.Zero) AppleRuntime.CFRelease(_cvTexY);
                if (_pixelBuffer != nint.Zero) AppleRuntime.CFRelease(_pixelBuffer);
                if (_ioSurface != nint.Zero) AppleRuntime.CFRelease(_ioSurface);
            }
            _deviceLifetime.Release();
        }
    }
}
