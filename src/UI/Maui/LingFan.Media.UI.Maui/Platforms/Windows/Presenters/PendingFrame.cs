using System.Buffers;
using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

/// <summary>
/// 一帧「已转换好、等 UI 线程绘制」的数据。
/// </summary>
/// <remarks>
/// <para><b>为什么要有这个中间对象</b>：<see cref="Win2DVideoRenderer.Present"/> 在管线线程，
/// 而 Win2D 的所有对象（<c>CanvasBitmap</c>、<c>CanvasDrawingSession</c>）只能在 UI 线程创建与使用。
/// 于是把「线程无关的像素数据 / GPU 纹理指针」放进本对象，跨线程交给绘制回调。</para>
/// <para><b>生命周期</b>：由 <see cref="Win2DVideoRenderer"/> 创建，绘制回调消费后立即
/// <see cref="Dispose"/>。持有池化字节数组时必须释放回池，否则每帧漏一个数组。</para>
/// <para>AOT 兼容：sealed、无反射。</para>
/// </remarks>
internal sealed class PendingFrame : IDisposable
{
    private byte[]? _buffer;
    private IntPtr _gpuTexture;
    private bool _disposed;

    private PendingFrame() { }

    /// <summary>像素来源：CPU 缓冲（BGRA32）。</summary>
    public bool IsSoftware => _buffer is not null;

    /// <summary>像素来源：GPU 纹理（BGRA，非共享、无同步原语，可直接被 D2D 采样）。</summary>
    public bool IsGpu => _gpuTexture != IntPtr.Zero;

    /// <summary>画面宽度（像素）。</summary>
    public int Width { get; private init; }

    /// <summary>画面高度（像素）。</summary>
    public int Height { get; private init; }

    /// <summary>旋转角度（0/90/180/270）。绘制时须据此旋转并交换宽高。</summary>
    public int RotationDegrees { get; private init; }

    /// <summary>池化 BGRA32 缓冲（紧凑排列，stride = Width * 4）。</summary>
    public byte[] Buffer => _buffer
        ?? throw new InvalidOperationException("本帧不是 CPU 缓冲帧，无 Buffer 可用。");

    /// <summary>GPU 纹理指针（<c>ID3D11Texture2D*</c>，BGRA）。</summary>
    public IntPtr GpuTexture => _gpuTexture;

    /// <summary>创建 CPU 缓冲帧。</summary>
    /// <param name="buffer">池化字节数组（所有权转移给本对象）。</param>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    /// <param name="rotationDegrees">旋转角度。</param>
    /// <returns>待绘制帧。</returns>
    public static PendingFrame FromBuffer(byte[] buffer, int width, int height, int rotationDegrees) => new()
    {
        _buffer = buffer,
        Width = width,
        Height = height,
        RotationDegrees = rotationDegrees,
    };

    /// <summary>创建 GPU 纹理帧。</summary>
    /// <param name="texture">BGRA 纹理指针（所有权转移给本对象，Dispose 时 Release）。</param>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    /// <param name="rotationDegrees">旋转角度。</param>
    /// <returns>待绘制帧。</returns>
    public static PendingFrame FromGpuTexture(IntPtr texture, int width, int height, int rotationDegrees) => new()
    {
        _gpuTexture = texture,
        Width = width,
        Height = height,
        RotationDegrees = rotationDegrees,
    };

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_buffer is not null)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null;
        }

        if (_gpuTexture != IntPtr.Zero)
        {
            System.Runtime.InteropServices.Marshal.Release(_gpuTexture);
            _gpuTexture = IntPtr.Zero;
        }
    }
}
