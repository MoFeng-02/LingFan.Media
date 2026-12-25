using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.GPUShare.Apple;

/// <summary>
/// Apple CVPixelBuffer 帧资源（中立承载）：持有 VideoToolbox 解码产出的 <c>CVPixelBufferRef</c>
/// 及其关联 <c>IOSurfaceRef</c>，供任意 GPU API 胶水（Metal IOSurface 导入等）零拷贝消费。
/// 只承载句柄与尺寸元数据，不含任何 GPU API 绑定。
/// </summary>
/// <remarks>
/// <para><b>为什么承载 CVPixelBuffer 而非裸 IOSurface</b>：VideoToolbox 的解码输出池以
/// CVPixelBuffer 为单位回收复用；只 retain IOSurface 而释放 CVPixelBuffer 会让缓冲提前回池、
/// 解码器复写仍在显示的像素（撕裂/花屏）。持有 CVPixelBuffer 引用即钉住整块缓冲，
/// IOSurface 句柄作为 GPU 导入入口一并暴露（借入引用，生命周期随 CVPixelBuffer）。</para>
/// <para><b>生命周期</b>：构造即持有一次 CVPixelBuffer 引用（+1，调用方出让所有权）。
/// 实现 <see cref="IShareableFrameResource"/>：托管原子计数门控 <c>CVPixelBufferRelease</c>——
/// 创建持有一份，TryRetain 加一、Release 减一，归零才释放；<see cref="Dispose"/> 等价释放创建者那份引用。
/// 下游可 Retain/Clone 跨回调零拷贝持有解码池缓冲，最后一份释放才归还池。
/// GPU 导入方（MTLTexture）持有各自对 IOSurface 的独立引用，与本资源互不干扰。</para>
/// <para><b>引用对账</b>：构造 +1 / 归零释放 -1；存活计数应稳定在 in-flight 峰值，
/// 持续增长即释放链未闭合（缓冲未归还解码池，将导致解码停摆）。</para>
/// <para><b>AOT 兼容</b>：sealed 类，零反射；CoreVideo 调用经 Apple.Shared 的 [LibraryImport] 绑定。</para>
/// </remarks>
public sealed unsafe partial class CVPixelBufferResource : IFrameResource, IShareableFrameResource, IGpuFrameResource
{
    private readonly nint _pixelBuffer;
    private readonly nint _ioSurface;
    private int _refCount = 1;
    private Action? _onLastRelease;
    private bool _disposed;

    // 引用对账：构造 +1 / 归零释放 -1；存活计数持续增长即释放链未闭合。
    private static long _liveCount;

    /// <summary>存活实例计数（诊断用：应稳定在 in-flight 峰值）。</summary>
    public static long LiveCount => Interlocked.Read(ref _liveCount);

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <summary>原生 <c>CVPixelBufferRef</c>（本资源持有 +1）。</summary>
    public nint PixelBufferHandle => _disposed ? nint.Zero : _pixelBuffer;

    /// <summary>关联 <c>IOSurfaceRef</c>（借入引用，生命周期随 CVPixelBuffer；GPU 导入入口）。
    /// 缓冲非 IOSurface-backed 时为 <see cref="nint.Zero"/>。</summary>
    public nint IOSurfaceHandle => _disposed ? nint.Zero : _ioSurface;

    /// <summary>初始化帧资源：接管一次 CVPixelBuffer 引用（调用方出让所有权，此后不得再释放）。</summary>
    /// <param name="pixelBuffer">CVPixelBufferRef（+1 所有权移交本资源）。</param>
    /// <param name="width">帧宽（像素）。</param>
    /// <param name="height">帧高（像素）。</param>
    /// <param name="format">像素格式（CPU 侧语义，如 NV12 / BGRA32）。</param>
    /// <exception cref="ArgumentException">句柄为空。</exception>
    public CVPixelBufferResource(nint pixelBuffer, int width, int height, PixelFormat format)
    {
        if (pixelBuffer == nint.Zero)
            throw new ArgumentException("CVPixelBufferRef 不能为空。", nameof(pixelBuffer));
        _pixelBuffer = pixelBuffer;
        // IOSurface 为借入引用（CVPixelBuffer 持有它）；本资源不另 retain，Dispose 亦不释放。
        _ioSurface = AppleRuntime.CVPixelBufferGetIOSurface(pixelBuffer);
        Width = width;
        Height = height;
        Format = format;
        Interlocked.Increment(ref _liveCount);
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

    /// <summary>释放一份引用（原子）。归零才归还解码池并触发归零续体。</summary>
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

    /// <summary>释放创建者那份引用（等价 <see cref="Release"/>；归零才释放底层）。</summary>
    public void Dispose() => Release();

    private void ReleaseUnderlying()
    {
        _disposed = true;
        Interlocked.Decrement(ref _liveCount);
        if (_pixelBuffer != nint.Zero)
            AppleRuntime.CFRelease(_pixelBuffer); // CVPixelBufferRef 是 CFType，CVPixelBufferRelease 等价 CFRelease
        _onLastRelease?.Invoke();
    }
}
