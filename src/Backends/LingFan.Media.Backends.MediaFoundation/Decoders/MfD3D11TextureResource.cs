using System.Buffers;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.Backends.MediaFoundation.Decoders;

/// <summary>
/// MF DXVA 硬件解码输出的 GPU 纹理帧资源。实现 <see cref="IGpuTextureResource"/>（Abstractions 中立契约）。
/// </summary>
/// <remarks>
/// <para><b>职责</b>：包装 MF 硬解经 <c>IMFDXGIBuffer.GetResource</c> 取出的 <c>ID3D11Texture2D*</c> COM 指针，
/// 供 <c>D3D11Renderer</c> 经 <see cref="IGpuTextureResource"/> 接口直接 GPU 拷贝（零拷贝路径），无需引用本 MF 模块。</para>
/// <para><b>引用计数</b>：<c>GetResource</c> 内部已 <c>QueryInterface</c> 增加引用；本资源持有该引用。
/// 无需额外 AddRef（与 FFmpeg <c>D3D11HardwareFrameResource</c> 的重复 AddRef 不同——FFmpeg 保留自身引用，
/// MF 的纹理引用由 GetResource 独立给出）。实现 <see cref="IShareableFrameResource"/>：托管原子计数门控底层释放，
/// 创建持有一份，TryRetain 加一、Release 减一，归零才释放 buffer 保活与纹理；下游可 Retain/Clone 跨回调零拷贝持有。</para>
/// <para><b>零拷贝链路</b>：MF 硬件 MFT -> IMFSample(DXGI 纹理) -> MfD3D11TextureResource（IGpuTextureResource）
/// -> D3D11Renderer CopySubresourceRegion -> BackBuffer -> SwapChain -> 显示（有头）；
/// 或 -> ProcessingFrameSink OnGpu（无头 GPU 回调）。</para>
/// <para><b>ReadbackToCpu</b>：MF DXVA 硬解纹理经 Vortice 回读为 BGRA32，供 Skia 软渲染兜底路径消费，
/// 使 GPU 解码的帧也能在控件内以 WriteableBitmap 上屏。</para>
/// <para><b>异步策略</b>：全部同步（sync/native 分类）——COM Release 为同步原生调用，无 I/O await。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射，实现中立 <see cref="IGpuTextureResource"/> 契约。</para>
/// </remarks>
internal sealed class MfD3D11TextureResource : IGpuTextureResource, IShareableFrameResource
{
    private int _refCount = 1;
    private Action? _onLastRelease;
    private readonly IntPtr _texturePtr;
    // DXVA 切片保活：持有提取来源的 IMFMediaBuffer 引用（GetBufferByIndex 已 AddRef）。
    // MF 解码器的表面复用由 sample/buffer 引用计数控制，ID3D11Texture2D 的 COM 引用只保
    // 「纹理对象不销毁」，保不住「切片内容不被下一帧覆写」。必须钉住 buffer 到本资源释放，
    // 否则渲染线程稍后采样到的是几帧之后的画面（抽帧/跳场景/尾段循环闪烁）。
    // 与 FFmpeg D3D11VA 的 AVFrame buf[0] 切片保活同构。
    private readonly IntPtr _bufferOwner;
    private bool _disposed;

    /// <summary>自报 GPU API：D3D11。</summary>
    public GPUApiType ApiType => GPUApiType.D3D11;

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public PixelFormat Format { get; }

    /// <inheritdoc/>
    public IntPtr NativeTextureHandle => _disposed ? IntPtr.Zero : _texturePtr;

    /// <inheritdoc/>
    public int SubresourceIndex { get; }

    /// <summary>
    /// 初始化 <see cref="MfD3D11TextureResource"/> 的新实例。
    /// </summary>
    /// <param name="texturePtr">MF DXVA 输出经 <c>IMFDXGIBuffer.GetResource</c> 取出的 ID3D11Texture2D COM 指针（已 AddRef，Dispose 时 Release）。</param>
    /// <param name="width">纹理宽度。</param>
    /// <param name="height">纹理高度。</param>
    /// <param name="format">像素格式（DXVA 标准输出 NV12）。</param>
    /// <param name="subresourceIndex">纹理数组索引（DXVA 输出纹理数组切片）。</param>
    /// <param name="bufferOwner">
    /// 提取来源的 IMFMediaBuffer COM 指针（已 AddRef，所有权转移给本实例，Dispose 时 Release）。
    /// 持有它钉住 DXVA 切片占用权，阻止解码器在渲染完成前把该切片复用给下一帧。
    /// 传 <see cref="IntPtr.Zero"/> 表示调用方无法提供保活（不推荐：切片可能被提前复用）。
    /// </param>
    internal MfD3D11TextureResource(IntPtr texturePtr, int width, int height, PixelFormat format, int subresourceIndex,
        IntPtr bufferOwner = default)
    {
        if (texturePtr == IntPtr.Zero)
            throw new ArgumentNullException(nameof(texturePtr));
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "纹理尺寸必须为正数。");

        _texturePtr = texturePtr;
        _bufferOwner = bufferOwner;
        Width = width;
        Height = height;
        Format = format;
        SubresourceIndex = subresourceIndex;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>MF DXVA 硬解纹理 CPU 回读（NV12->BGRA），供 Skia 软渲染兜底路径消费，
    /// 使 GPU 解码的帧也能在控件内以 WriteableBitmap 上屏，不必退回软件解码。</para>
    /// <para>本类持有纹理 COM 指针（GetResource 已 AddRef、Dispose Release），
    /// 故 Vortice 包装 <c>srcTexture</c> 与本实例共享同一指针、无 finalizer，<b>绝不 Dispose</b> 以免重复 Release。</para>
    /// </remarks>
    public GpuTextureReadback ReadbackToCpu()
    {
        // 回读实现在 GPUShare.D3D11.D3D11TextureReadback（staging + Map + NV12->BGRA）。
        // 纹理 COM 引用归本类所有（构造 AddRef / Dispose Release），共享实现不改变引用计数。
        return LingFan.Media.GPUShare.D3D11.Readback.D3D11TextureReadback.Read(_texturePtr, SubresourceIndex, Format);
    }

    /// <summary>
    /// 拷贝本帧资源：GPU 设备侧拷贝优先（独立新纹理），不可用时回退 CPU 回读（BGRA32）。
    /// </summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed) return false;

        // GPU blit 优先：拷入独立单切片纹理，脱离解码器纹理数组。
        IntPtr dstPtr = LingFan.Media.GPUShare.D3D11.Readback.D3D11TextureCopy.Copy(_texturePtr, SubresourceIndex);
        if (dstPtr != IntPtr.Zero)
        {
            copy = new LingFan.Media.GPUShare.D3D11.D3D11StandaloneTextureResource(dstPtr, Width, Height, Format);
            return true;
        }

        // CPU 回读回退：回读结果（BGRA32）作为零拷贝所有者，随本资源释放归还池数组。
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

    /// <summary>导出中立出口描述符（DXGI 共享 NT 句柄，供下游一次映射为 D3D11 导入源）。</summary>
    public bool TryExport(out FrameExportDescriptor descriptor)
    {
        if (_disposed) { descriptor = default; return false; }
        return LingFan.Media.GPUShare.D3D11.D3D11FrameExporter.TryExport(_texturePtr, SubresourceIndex, Width, Height, Format, out descriptor);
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

    /// <summary>释放一份引用（原子）。归零才释放底层并触发归零续体。</summary>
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

    /// <summary>
    /// 释放 COM 引用：先放 buffer 保活（切片占用权归还解码器），再放纹理对象引用。
    /// 顺序与 FFmpeg D3D11VA 资源一致——切片回池期间纹理对象必须仍存活。
    /// </summary>
    private void ReleaseUnderlying()
    {
        _disposed = true;

        if (_bufferOwner != IntPtr.Zero)
        {
            Marshal.Release(_bufferOwner);
        }

        if (_texturePtr != IntPtr.Zero)
        {
            Marshal.Release(_texturePtr);
        }

        _onLastRelease?.Invoke();
    }
}
