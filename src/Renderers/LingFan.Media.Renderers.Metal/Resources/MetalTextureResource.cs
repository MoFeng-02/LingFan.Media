using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Metal 纹理帧资源。实现 <see cref="IFrameResource"/> 与 <see cref="IShareableFrameResource"/>。
/// </summary>
/// <remarks>
/// <para>封装 MTLTexture（macOS / iOS）原生句柄的通用承载。IOSurface 零拷贝路径由
/// <see cref="MetalIOSurfaceTextureResource"/>（实现 <see cref="IGpuTextureResource"/>）承担；
/// 本类型保留为非 IOSurface 来源纹理的合法 <see cref="IFrameResource"/> 承载。</para>
/// <para><b>所有权</b>：托管原子计数门控释放——创建持有一份，TryRetain 加一、Release 减一，
/// 归零时若构造参数 <c>ownsHandle</c> 为 <see langword="true"/> 经 <see cref="AppleRuntime.objc_release"/>
/// 释放原生纹理，否则仅解除托管引用（句柄由外部所有者管理）。<see cref="Dispose"/> 等价于释放创建者那份引用。
/// 下游可 Retain/Clone 跨回调持有，最后一份释放才真正归还。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class MetalTextureResource : IFrameResource, IShareableFrameResource
{
    private readonly nint _texture;
    private readonly bool _ownsHandle;
    private int _refCount = 1;
    private Action? _onLastRelease;
    private bool _disposed;

    /// <summary>初始化 <see cref="MetalTextureResource"/> 的新实例。</summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">像素格式。</param>
    /// <param name="texture">MTLTexture* 原生句柄。</param>
    /// <param name="ownsHandle">是否拥有句柄所有权（<see langword="true"/> 时 Dispose 释放之）。</param>
    public MetalTextureResource(int width, int height, PixelFormat format, nint texture, bool ownsHandle = false)
    {
        Width = width;
        Height = height;
        Format = format;
        _texture = texture;
        _ownsHandle = ownsHandle;
    }

    /// <inheritdoc />
    public int Width { get; }

    /// <inheritdoc />
    public int Height { get; }

    /// <inheritdoc />
    public PixelFormat Format { get; }

    /// <summary>原生 MTLTexture 句柄（MTLTexture*）。</summary>
    public nint NativeTextureHandle => _disposed ? nint.Zero : _texture;

    /// <inheritdoc />
    public bool IsDisposed => _disposed;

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

    /// <summary>释放一份引用（原子）。归零才释放原生纹理（仅当拥有所有权）并触发归零续体。</summary>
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

        if (_ownsHandle && _texture != nint.Zero)
            AppleRuntime.objc_release(_texture);

        _onLastRelease?.Invoke();
    }
}
