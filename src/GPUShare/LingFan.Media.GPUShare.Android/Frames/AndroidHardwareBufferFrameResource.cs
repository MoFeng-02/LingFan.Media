using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.GPUShare.Android;

/// <summary>
/// Android HardwareBuffer 帧资源（中立承载）：持有解码侧产出的 <c>AHardwareBuffer</c> 句柄，
/// 供任意 GPU API 胶水（Vulkan 外部内存 / EGLImage）导入采样。只承载句柄与尺寸元数据，
/// 不含任何 GPU API 绑定。
/// </summary>
/// <remarks>
/// <para><b>生命周期</b>：构造即持有一次 AHB 引用（+1）；实现 <see cref="IShareableFrameResource"/>，
/// <see cref="TryRetain"/> 增加引用、<see cref="Release"/> 减少引用，计数归零时才调用
/// <c>AHardwareBuffer_release</c>。导入方（EGLImage / VkImage）只在导入期间借用句柄，
/// 跨帧持有导入纹理时须先 <see cref="TryRetain"/> 一份引用，纹理释放后再 <see cref="Release"/>。</para>
/// <para><b>AHB 引用对账</b>：构造 +1，引用计数归零 -1；存活计数应稳定在 in-flight 峰值，
/// 持续增长即释放链未闭合（引用未归还 gralloc）。</para>
/// <para><b>AOT 兼容</b>：裸 P/Invoke（<c>[LibraryImport]</c>），零反射。</para>
/// </remarks>
public sealed unsafe partial class AndroidHardwareBufferFrameResource : IShareableFrameResource, IGpuFrameResource
{
    private readonly IntPtr _ahbHandle;
    private int _refCount = 1;
    private Action? _onLastRelease;

    // AHB 引用对账：构造 +1 / Dispose -1；存活计数持续增长即 Dispose 链未闭合。
    internal static long LiveCount => System.Threading.Interlocked.Read(ref _liveCount);
    private static long _liveCount;

    /// <summary>帧宽（像素）。</summary>
    public int Width { get; }

    /// <summary>帧高（像素）。</summary>
    public int Height { get; }

    /// <summary>像素格式（CPU 侧语义）。</summary>
    public PixelFormat Format { get; }

    /// <summary>原生 <c>AHardwareBuffer</c> 句柄。</summary>
    public IntPtr AhbHandle => _ahbHandle;

    /// <inheritdoc/>
    public bool IsDisposed => System.Threading.Volatile.Read(ref _refCount) <= 0;

    /// <summary>当前引用计数（1=仅创建者；&gt;1=存在共享引用；0=已释放）。</summary>
    public int RefCount => System.Threading.Volatile.Read(ref _refCount);

    /// <summary>初始化帧资源：接管一次 AHB 引用（调用方出让所有权）。</summary>
    public AndroidHardwareBufferFrameResource(IntPtr ahbHandle, int width, int height, PixelFormat format)
    {
        _ahbHandle = ahbHandle;
        Width = width;
        Height = height;
        Format = format;
        System.Threading.Interlocked.Increment(ref _liveCount);
        // 泄漏对账日志（每 64 帧一条）：Live 应稳定在 in-flight 峰值（由解码池在途帧数决定）；持续上涨即泄漏。
        if (LiveCount % 64 == 1)
            Console.WriteLine($"[AHB-LEAK] live={LiveCount}");
    }

    /// <inheritdoc/>
    public bool TryRetain()
    {
        int current;
        do
        {
            current = System.Threading.Volatile.Read(ref _refCount);
            if (current <= 0) return false;
        } while (System.Threading.Interlocked.CompareExchange(ref _refCount, current + 1, current) != current);
        return true;
    }

    /// <inheritdoc/>
    public bool Release()
    {
        int current;
        do
        {
            current = System.Threading.Volatile.Read(ref _refCount);
            if (current <= 0) return false;
        } while (System.Threading.Interlocked.CompareExchange(ref _refCount, current - 1, current) != current);

        if (current - 1 == 0)
            ReleaseUnderlying();
        return true;
    }

    /// <inheritdoc/>
    public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;

    /// <inheritdoc/>
    public void Dispose() => Release();

    private void ReleaseUnderlying()
    {
        System.Threading.Interlocked.Decrement(ref _liveCount);
        if ((LiveCount % 64) == 0)
            Console.WriteLine($"[AHB-LEAK] disposed live={LiveCount}");
        if (_ahbHandle != IntPtr.Zero)
            AHardwareBufferRelease(_ahbHandle);

        // 归零续体（帧池交叠挂起重回收）：底层释放后触发，至多一次。
        _onLastRelease?.Invoke();
    }

    // NDK AHardwareBuffer_release：释放一个 AHardwareBuffer 引用（+1 由本类持有）。
    // 源生成 P/Invoke（AOT 友好），EntryPoint 显式带下划线（与 GL 桥/共享表面源同款声明一致）。
    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_release")]
    private static partial void AHardwareBufferRelease(IntPtr buffer);
}
