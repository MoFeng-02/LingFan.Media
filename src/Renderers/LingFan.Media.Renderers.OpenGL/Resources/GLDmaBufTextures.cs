using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.Shared;

namespace LingFan.Media.Renderers.OpenGL;

/// <summary>
/// 跨 API 零拷贝 GL 纹理帧资源（Linux：EGL_EXT_image_dma_buf_import 导入的 VAAPI dma_buf）。
/// </summary>
/// <remarks>
/// <para>由 <see cref="OpenGLGpuFrameProducer"/> 经 <c>eglCreateImageKHR</c> + <c>glEGLImageTargetTexture2DOES</c>
/// 把 VAAPI dma_buf 绑定为 GL 纹理后构造，经中立 <see cref="IGpuTextureResource"/> 交由渲染器直接采样（零拷贝）。</para>
/// <para><b>生命周期</b>：Dispose 在当前 EGL/GL 上下文下——先 <c>glDeleteTextures</c>，再 <c>eglDestroyImageKHR</c>；
/// EGLDisplay 由生产者（离屏共享组所有者）持有，此处不释放。</para>
/// <para><b>状态</b>：单平面变体（旧路径）；当前 NV12 由 <see cref="GLDmaBufNv12Texture"/> 双平面实现替代。
/// 解码侧现已产出 <see cref="GpuFrameImportKind.LinuxDmaBufFd"/>，可用性探测失败即回落软解（S_OK不等于被接受）。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed unsafe class GLEglDmaBufTexture : IFrameResource, IGpuTextureResource
{
    private readonly uint _textureId;
    private readonly int _subresourceIndex;
    private readonly nint _eglDisplay;
    private readonly nint _eglImage;
    private readonly OpenGLOffscreenDeviceContext _glContext;
    private readonly SharedResourceLifetime _contextLifetime;
    private readonly object _lock = new();
    private bool _disposed;

    /// <summary>自报 GPU API：OpenGL（dma_buf 导入后的 GL 纹理）。</summary>
    public GPUApiType ApiType => GPUApiType.OpenGL;

    /// <inheritdoc/>
    public int Width { get; }
    /// <inheritdoc/>
    public int Height { get; }
    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <summary>初始化 <see cref="GLEglDmaBufTexture"/> 的新实例。</summary>
    public GLEglDmaBufTexture(
        int width, int height, PixelFormat format,
        uint textureId, nint eglDisplay, nint eglImage,
        OpenGLOffscreenDeviceContext glContext, int subresourceIndex = 0)
    {
        Width = width;
        Height = height;
        Format = format;
        _textureId = textureId;
        _eglDisplay = eglDisplay;
        _eglImage = eglImage;
        _glContext = glContext;
        _contextLifetime = glContext.Lifetime;
        _contextLifetime.Retain();
        _subresourceIndex = subresourceIndex;
    }

    IntPtr IGpuTextureResource.NativeTextureHandle => (IntPtr)_textureId;

    int IGpuTextureResource.SubresourceIndex => _subresourceIndex;

    /// <summary>拷贝：dma_buf GL 纹理设备侧 blit 与 CPU 回读均未实装（Linux 端点），自报不支持（不假绿）。</summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        return false;
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">CPU 回读未实现：dma_buf 零拷贝纹理由渲染器直接采样，不走 CPU 回读。
    /// 本类为单平面旧路径变体，NV12 已由 <see cref="GLDmaBufNv12Texture"/> 双平面实现替代（见类 remarks）。</exception>
    public GpuTextureReadback ReadbackToCpu()
        => throw new NotSupportedException(
            "GLEglDmaBufTexture.ReadbackToCpu 为未来端点：解码侧 VAAPI→EGL 导入尚未启用（见零拷贝架构约束）。");

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _glContext.EnsureCreated();
        lock (_glContext.GlAccessLock)
        lock (_glContext.Lifetime.SyncRoot)
        {
            _glContext.MakeCurrent();
            try
            {
                uint tex = _textureId;
                GLNative.glDeleteTextures(1, &tex);
            }
            finally
            {
                _glContext.ReleaseCurrent();
            }
        }

        if (_eglImage != nint.Zero)
            EglDmaBufImport.EglDestroyImageKHR(_eglDisplay, _eglImage);
        _contextLifetime.Release();
    }
}

/// <summary>
/// 跨 API 零拷贝 GL 纹理帧资源（Linux：EGL_EXT_image_dma_buf_import 导入的 VAAPI NV12 dma_buf，双平面）。
/// </summary>
/// <remarks>
/// <para>由 <see cref="OpenGLGpuFrameProducer"/> 把 composed 双平面 dma_buf 拆为 Y / UV 两个 EGLImage
/// 并各自绑为 GL 纹理，经中立 <see cref="IGpuTextureResource"/> 交由渲染器用 NV12 shader 采样（零拷贝）。
/// 平面格式随位深：NV12 为 Y(R8) / UV(GR88)，P010 为 Y(R16) / UV(GR16)——着色器按归一化值取 .r / .rg，
/// 两种位深共用同一采样路径。</para>
/// <para><b>生命周期</b>：计数归零时在当前 EGL/GL 上下文下——先 <c>glDeleteTextures</c>（两纹理），再
/// <c>eglDestroyImageKHR</c>（两 EGLImage）；EGLDisplay 由生产者（离屏共享组所有者）持有，此处不释放。</para>
/// <para><b>引用计数</b>：实现 <see cref="IShareableFrameResource"/>——托管原子计数门控底层释放：
/// 创建持有一份，TryRetain 加一、Release 减一，归零才执行上述销毁序列并释放源缓冲钉扎。
/// 下游（AI 推理 / 特效 / 分析）可 Retain/Clone 跨回调零拷贝持有，最后一份释放才真正归还。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed unsafe partial class GLDmaBufNv12Texture : IFrameResource, IGpuTextureResource, IShareableFrameResource
{
    private readonly uint _yTexture;
    private readonly uint _uvTexture;
    private readonly nint _eglDisplay;
    private readonly nint _eglImageY;
    private readonly nint _eglImageUV;
    private readonly OpenGLOffscreenDeviceContext _glContext;
    private readonly SharedResourceLifetime _contextLifetime;
    private readonly IDisposable? _lifetimeOwner;
    private readonly bool _uvSingleChannel;
    private readonly int _uvTextureWidth;
    private readonly int[] _ownedFds;
    private int _refCount = 1;
    private int _contextLeaseTaken;
    private Action? _onLastRelease;
    private bool _disposed;

    /// <summary>自报 GPU API：OpenGL（dma_buf 导入后的 GL 纹理）。</summary>
    public GPUApiType ApiType => GPUApiType.OpenGL;

    /// <inheritdoc/>
    public int Width { get; }
    /// <inheritdoc/>
    public int Height { get; }
    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <summary>Y 平面 GL 纹理（NV12 为 R8、P010 为 R16）。</summary>
    public uint YTexture => _yTexture;
    /// <summary>UV 平面 GL 纹理（NV12 为 GR88、P010 为 R16 全宽单通道）。</summary>
    public uint UVTexture => _uvTexture;
    /// <summary>UV 平面是否为单通道纹理（P010：U/V 为相邻样本，须由着色器按色度对取两个样本）。</summary>
    public bool UvSingleChannel => _uvSingleChannel;
    /// <summary>UV 平面纹理宽度（像素）：NV12 为宽/2，P010 单通道为全宽。</summary>
    public int UvTextureWidth => _uvTextureWidth;

    /// <summary>初始化 <see cref="GLDmaBufNv12Texture"/> 的新实例。</summary>
    /// <param name="width">纹理宽度（像素）。</param>
    /// <param name="height">纹理高度（像素）。</param>
    /// <param name="format">导入的像素格式（NV12 / P010），供下游自报与诊断。</param>
    /// <param name="yTexture">Y 平面 GL 纹理（NV12 为 R8、P010 为 R16）。</param>
    /// <param name="uvTexture">UV 平面 GL 纹理（NV12 为 GR88、P010 为 R16 全宽单通道）。</param>
    /// <param name="eglDisplay">EGL 显示（由生产者持有，此处不释放）。</param>
    /// <param name="eglImageY">Y 平面 EGLImage。</param>
    /// <param name="eglImageUV">UV 平面 EGLImage。</param>
    /// <param name="glContext">GL 上下文（用于 Dispose 时在当前上下文下删除纹理）。</param>
    /// <param name="lifetimeOwner">源缓冲寿命钉扎所有者（解码侧克隆帧）。EGLImage 只引用 dma_buf 底层内存，
    /// 不复制像素；源缓冲一旦回池即被后续解码覆写，纹理采样会读到正在写入的像素。
    /// 本纹理 Dispose 时一并释放，保证 GL 采样期间源缓冲不被回收。</param>
    /// <param name="uvSingleChannel">UV 平面是否为单通道纹理（P010）。</param>
    /// <param name="uvTextureWidth">UV 平面纹理宽度（像素）。</param>
    /// <param name="subresourceIndex">子资源索引。</param>
    /// <param name="ownedFds">最终销毁 EGLImage 后须关闭的 dma_buf fd，调用前已去重。</param>
    public GLDmaBufNv12Texture(
        int width, int height, PixelFormat format, uint yTexture, uint uvTexture,
        nint eglDisplay, nint eglImageY, nint eglImageUV,
        OpenGLOffscreenDeviceContext glContext, IDisposable? lifetimeOwner = null,
        bool uvSingleChannel = false, int uvTextureWidth = 0,
        int subresourceIndex = 0, int[]? ownedFds = null)
    {
        Width = width;
        Height = height;
        Format = format;
        _yTexture = yTexture;
        _uvTexture = uvTexture;
        _eglDisplay = eglDisplay;
        _eglImageY = eglImageY;
        _eglImageUV = eglImageUV;
        _glContext = glContext;
        _contextLifetime = glContext.Lifetime;
        _contextLifetime.Retain();
        _contextLeaseTaken = 1;
        _lifetimeOwner = lifetimeOwner;
        _uvSingleChannel = uvSingleChannel;
        _uvTextureWidth = uvTextureWidth;
        _ownedFds = ownedFds ?? [];
    }

    IntPtr IGpuTextureResource.NativeTextureHandle => _disposed ? IntPtr.Zero : (IntPtr)_yTexture;

    int IGpuTextureResource.SubresourceIndex => 0;

    /// <summary>优先复制两个独立 GL 纹理平面；设备复制不可用时回读为同格式 CPU 资源。</summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        if (_disposed || Format is not (PixelFormat.NV12 or PixelFormat.P010))
        {
            copy = null;
            return false;
        }
        var planes = new[]
        {
            (_yTexture, Width, Height, Format == PixelFormat.P010, true),
            (_uvTexture, _uvTextureWidth, (Height + 1) / 2, Format == PixelFormat.P010, _uvSingleChannel),
        };
        if (GLTextureCopier.TryCopyPlanes(_glContext, planes, out uint[] textures))
        {
            copy = new GLDmaBufNv12Texture(Width, Height, Format, textures[0], textures[1],
                _eglDisplay, nint.Zero, nint.Zero, _glContext, null,
                _uvSingleChannel, _uvTextureWidth);
            return true;
        }
        if (GLTextureReadback.TryReadPlanes(_glContext, planes, Width, Height, Format,
            out SoftwareFrameResource? software))
        {
            copy = software;
            return true;
        }
        copy = null;
        return false;
    }

    /// <inheritdoc/>
    public GpuTextureReadback ReadbackToCpu()
    {
        if (_disposed || !GLTextureReadback.TryReadPlanes(_glContext,
            [
                (_yTexture, Width, Height, Format == PixelFormat.P010, true),
                (_uvTexture, _uvTextureWidth, (Height + 1) / 2, Format == PixelFormat.P010, _uvSingleChannel),
            ], Width, Height, Format, out SoftwareFrameResource? resource) || resource is null)
            throw new NotSupportedException("OpenGL 双平面纹理无法回读；纹理已释放或当前上下文不支持回读附件。");
        using (resource)
            return new GpuTextureReadback(Width, Height, Format, resource.Data.ToArray(), resource.Stride);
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

    /// <summary>释放一份引用（原子）。归零才销毁 GL/EGL 资源并触发归零续体。</summary>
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
    /// <remarks>释放创建者那份引用（等价 <see cref="Release"/>；归零才销毁底层）。</remarks>
    public void Dispose() => Release();

    /// <summary>
    /// 销毁 GL 纹理与 EGLImage，随后释放源缓冲钉扎并触发归零续体。
    /// </summary>
    /// <remarks>
    /// 顺序固定：先删 GL 纹理、再毁 EGLImage（GL 不再引用 dma_buf 内存），最后释放钉扎所有者
    /// （VA surface 此刻方可回池）。销毁发生在触发最后一次 Release 的线程上，在当前 EGL/GL 上下文下执行。
    /// </remarks>
    private void ReleaseUnderlying()
    {
        _disposed = true;
        try
        {
            ReleaseGlResources();
        }
        finally
        {
            foreach (int fd in _ownedFds)
                if (fd >= 0) _ = close(fd);
            _lifetimeOwner?.Dispose();
            if (Interlocked.Exchange(ref _contextLeaseTaken, 0) != 0)
                _contextLifetime.Release();
            _onLastRelease?.Invoke();
        }
    }

    /// <summary>在当前 EGL/GL 上下文销毁纹理与视图。</summary>
    private void ReleaseGlResources()
    {
        _glContext.EnsureCreated();
        lock (_glContext.GlAccessLock)
        lock (_glContext.Lifetime.SyncRoot)
        {
            _glContext.MakeCurrent();
            try
            {
                uint y = _yTexture, uv = _uvTexture;
                GLNative.glDeleteTextures(1, &y);
                GLNative.glDeleteTextures(1, &uv);
            }
            finally
            {
                _glContext.ReleaseCurrent();
            }
        }

        if (_eglImageY != nint.Zero) EglDmaBufImport.EglDestroyImageKHR(_eglDisplay, _eglImageY);
        if (_eglImageUV != nint.Zero) EglDmaBufImport.EglDestroyImageKHR(_eglDisplay, _eglImageUV);
    }

    [System.Runtime.InteropServices.LibraryImport("libc")]
    private static partial int close(int fd);
}
