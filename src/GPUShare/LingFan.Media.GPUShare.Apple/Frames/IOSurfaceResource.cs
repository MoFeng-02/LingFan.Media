using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.GPUShare.Apple;

/// <summary>
/// Apple IOSurface 帧资源（中立承载）：持有一块独立的 <c>IOSurfaceRef</c> 引用，
/// 供任意 GPU API 胶水零拷贝导入。适用于产出方直接交付 IOSurface（无 CVPixelBuffer 包装）的场景。
/// </summary>
/// <remarks>
/// <para><b>与 <see cref="CVPixelBufferResource"/> 的分工</b>：VideoToolbox 解码输出请用
/// CVPixelBufferResource（钉住解码池缓冲防复写）；本类型面向「已是独立 IOSurface、
/// 与解码池无涉」的帧（如宿主合成器 / 跨进程共享表面）。</para>
/// <para><b>生命周期</b>：构造即 <c>CFRetain</c> 取得自有 +1（借入语义，调用方保留自己的引用），
/// <see cref="Dispose"/> 时 <c>CFRelease</c> 释放。IOSurfaceRef 是 CFType，引用计数经 CoreFoundation。</para>
/// <para><b>AOT 兼容</b>：sealed 类，零反射；调用经 Apple.Shared 的 [LibraryImport] 绑定。</para>
/// </remarks>
public sealed class IOSurfaceResource : IFrameResource
{
    private readonly nint _surface;
    private bool _disposed;

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <summary>原生 <c>IOSurfaceRef</c>（本资源持有 +1）。</summary>
    public nint IOSurfaceHandle => _surface;

    /// <summary>初始化帧资源：对借入的 IOSurface 取得自有引用（调用方引用不受影响）。</summary>
    /// <param name="ioSurface">IOSurfaceRef（借入；本资源自行 CFRetain）。</param>
    /// <param name="width">帧宽（像素）。</param>
    /// <param name="height">帧高（像素）。</param>
    /// <param name="format">像素格式（CPU 侧语义）。</param>
    /// <exception cref="ArgumentException">句柄为空。</exception>
    public IOSurfaceResource(nint ioSurface, int width, int height, PixelFormat format)
    {
        if (ioSurface == nint.Zero)
            throw new ArgumentException("IOSurfaceRef 不能为空。", nameof(ioSurface));
        _surface = AppleRuntime.CFRetain(ioSurface);
        Width = width;
        Height = height;
        Format = format;
    }

    /// <summary>释放本资源持有的 IOSurface 引用。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_surface != nint.Zero)
            AppleRuntime.CFRelease(_surface);
    }
}