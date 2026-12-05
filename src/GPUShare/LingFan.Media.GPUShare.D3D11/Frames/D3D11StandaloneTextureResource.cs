using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.D3D11.Readback;

namespace LingFan.Media.GPUShare.D3D11;

/// <summary>
/// 独立拥有的 D3D11 纹理帧资源（单切片、可采样）——GPU 拷贝产物与跨模块共享纹理的中立包装。
/// </summary>
/// <remarks>
/// <para>消费方：硬解帧资源 <c>TryCopy</c> 的 GPU blit 产物（脱离解码器纹理数组与池引用），
/// 以及任何需要独立持有 ID3D11Texture2D 的场景。实现中立 <see cref="IGpuTextureResource"/>。</para>
/// <para>引用计数：构造传入的指针须已 AddRef（所有权转移给本实例），<see cref="Dispose"/> 时 Release。</para>
/// <para>异步策略：同步（sync/native 分类）。</para>
/// </remarks>
public sealed class D3D11StandaloneTextureResource : IGpuTextureResource
{
    private readonly IntPtr _texturePtr;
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
    public int SubresourceIndex => 0;

    /// <summary>初始化独立纹理资源。</summary>
    /// <param name="texturePtr">ID3D11Texture2D COM 指针（已 AddRef，所有权转移，Dispose 时 Release）。</param>
    /// <param name="width">宽度。</param>
    /// <param name="height">高度。</param>
    /// <param name="format">像素格式。</param>
    public D3D11StandaloneTextureResource(IntPtr texturePtr, int width, int height, PixelFormat format)
    {
        if (texturePtr == IntPtr.Zero) throw new ArgumentNullException(nameof(texturePtr));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        _texturePtr = texturePtr;
        Width = width;
        Height = height;
        Format = format;
    }

    /// <inheritdoc/>
    public GpuTextureReadback ReadbackToCpu() => D3D11TextureReadback.Read(_texturePtr, 0, Format);

    /// <summary>拷贝：GPU 设备侧拷贝优先，不可用时回退 CPU 回读（BGRA32）。</summary>
    public bool TryCopy(out IFrameResource? copy)
    {
        copy = null;
        if (_disposed) return false;
        IntPtr dstPtr = D3D11TextureCopy.Copy(_texturePtr, 0);
        if (dstPtr != IntPtr.Zero)
        {
            copy = new D3D11StandaloneTextureResource(dstPtr, Width, Height, Format);
            return true;
        }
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
        return D3D11FrameExporter.TryExport(_texturePtr, 0, Width, Height, Format, out descriptor);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_texturePtr != IntPtr.Zero) Marshal.Release(_texturePtr);
    }
}