using System.Runtime.InteropServices;
using LingFan.Media.GPUShare.D3D11;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

/// <summary>
/// 渲染器侧的 NV12 到 BGRA 转换：用 <c>ID3D11VideoProcessor</c> 在 GPU 内完成，全程无 CPU 回读。
/// </summary>
/// <remarks>
/// <para><b>为什么不复用 <c>D3D11Nv12ToRgbaConverter</c></b>：那个是「跨 API 交付」用的——
/// 它每帧新建纹理、建 DXGI 共享句柄、配 KeyedMutex，因为消费方是<b>另一个设备</b>上的导入者。
/// 本渲染器与解码器共用同一个 <c>ID3D11Device</c>，不需要任何共享机制；
/// 而且每帧新建 1080p 纹理在 60fps 下是明显的分配压力。本类因此：
/// 缓存输出纹理、不建共享句柄、不加 KeyedMutex、直接产出可被 Direct2D 采样的纹理。</para>
/// <para><b>与 Avalonia 层的对应关系</b>：Avalonia 的 <c>SkiaVideoPresenter.Yuv.cs</c> 也自己实现
/// YUV 转换（那边是 CPU 逐像素，因为 Skia 走软渲染兜底）。渲染器侧自备转换是本仓的分工，
/// 不属于「重复实现共享层能力」。</para>
/// <para><b>纹理属性</b>：<c>BindRenderTarget</c>（VideoProcessor 输出视图硬性要求）+
/// <c>BindShaderResource</c>（Direct2D <c>CreateBitmapFromDxgiSurface</c> 硬性要求）。
/// <c>MiscFlags = 0</c>：同设备使用，无需共享。</para>
/// <para><b>线程</b>：所有方法只在管线线程（Present 路径）调用，内部有锁保护重建。</para>
/// <para>AOT 兼容：sealed、无反射、手写 vtable 经 <see cref="D3D11Interop"/>。</para>
/// </remarks>
internal sealed unsafe partial class BgraGpuConverter : IDisposable
{
    /// <summary>BT.709 limited range 的流色彩空间枚举值（D3D11_VIDEO_PROCESSOR_COLOR_SPACE.Value）。</summary>
    private const uint StreamColorSpaceBt709 = 0x0C;

    /// <summary>输出色彩空间：0-255 全范围 RGB。</summary>
    private const uint OutputColorSpaceFullRange = 0x10;

    /// <summary>D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE。</summary>
    private const uint FrameFormatProgressive = 0;

    private readonly IntPtr _devicePtr;
    private readonly IntPtr _contextPtr;
    private readonly IntPtr _videoDevicePtr;
    private readonly IntPtr _videoContextPtr;
    private readonly ILogger? _logger;
    private readonly object _gate = new();

    private IntPtr _enumerator;
    private IntPtr _processor;
    private IntPtr _outputTexture;
    private int _outputWidth;
    private int _outputHeight;
    private bool _disposed;

    /// <summary>
    /// 初始化 <see cref="BgraGpuConverter"/> 的新实例。
    /// </summary>
    /// <param name="devicePtr"><c>ID3D11Device*</c>（与解码器共用）。</param>
    /// <param name="contextPtr"><c>ID3D11DeviceContext*</c>。</param>
    /// <param name="logger">日志（可为 null）。</param>
    /// <exception cref="NotSupportedException">设备不支持视频处理器。</exception>
    public BgraGpuConverter(IntPtr devicePtr, IntPtr contextPtr, ILogger? logger)
    {
        if (devicePtr == IntPtr.Zero || contextPtr == IntPtr.Zero)
            throw new NotSupportedException("Win2D 渲染器需要有效的 D3D11 设备与上下文（宿主未提供）。");

        _devicePtr = devicePtr;
        _contextPtr = contextPtr;
        _logger = logger;

        _videoDevicePtr = D3D11Interop.QueryInterface(devicePtr, D3D11Interop.IID_ID3D11VideoDevice);
        if (_videoDevicePtr == IntPtr.Zero)
            throw new NotSupportedException("D3D11 设备不支持视频处理器（ID3D11VideoDevice 不可用）。");

        try
        {
            _videoContextPtr = D3D11Interop.QueryInterface(contextPtr, D3D11Interop.IID_ID3D11VideoContext);
        }
        catch (COMException ex)
        {
            D3D11Interop.Release(_videoDevicePtr);
            _videoDevicePtr = IntPtr.Zero;
            throw new NotSupportedException("D3D11 上下文不支持视频处理器（ID3D11VideoContext 不可用）。", ex);
        }
    }

    /// <summary>
    /// 把 NV12 纹理（指定切片）转换为 BGRA 纹理，返回纹理指针（引用计数已 +1，调用方负责 Release）。
    /// </summary>
    /// <param name="nv12TexturePtr">NV12 纹理指针（<c>avFrame-&gt;data[0]</c>）。</param>
    /// <param name="subresourceIndex">数组切片索引（<c>avFrame-&gt;data[1]</c>）。</param>
    /// <param name="width">帧宽。</param>
    /// <param name="height">帧高。</param>
    /// <param name="failure">失败时的异常。</param>
    /// <returns>成功返回 BGRA 纹理指针；失败返回 <see cref="IntPtr.Zero"/>。</returns>
    public IntPtr Convert(IntPtr nv12TexturePtr, int subresourceIndex, int width, int height, out Exception? failure)
    {
        failure = null;
        if (_disposed)
        {
            failure = new ObjectDisposedException(nameof(BgraGpuConverter));
            return IntPtr.Zero;
        }

        if (nv12TexturePtr == IntPtr.Zero || width <= 0 || height <= 0)
        {
            failure = new ArgumentException($"无效输入：texture=0x{nv12TexturePtr:X} W={width} H={height}");
            return IntPtr.Zero;
        }

        lock (_gate)
        {
            IntPtr inputView = IntPtr.Zero;
            IntPtr outputView = IntPtr.Zero;
            try
            {
                // 内容描述必须用纹理实际尺寸（含宏块对齐填充），用帧尺寸会被驱动判为维度不匹配。
                var inputDesc = D3D11Interop.GetTexture2DDesc(nv12TexturePtr);
                EnsureProcessor((int)inputDesc.Width, (int)inputDesc.Height, width, height);
                EnsureOutputTexture(width, height);

                inputView = D3D11Interop.CreateVideoProcessorInputView(
                    _videoDevicePtr, nv12TexturePtr, _enumerator,
                    new D3D11VideoProcessorInputViewDesc
                    {
                        FourCC = 0,
                        ViewDimension = 1, // D3D11_VPIV_DIMENSION_TEXTURE_2D
                        MipSlice = 0,
                        ArraySlice = (uint)subresourceIndex,
                    });

                outputView = D3D11Interop.CreateVideoProcessorOutputView(
                    _videoDevicePtr, _outputTexture, _enumerator,
                    new D3D11VideoProcessorOutputViewDesc
                    {
                        ViewDimension = 1, // D3D11_VPOV_DIMENSION_TEXTURE2D
                        MipSlice = 0,
                    });

                // 裁剪掉宏块对齐产生的填充行/列，否则画面底部/右侧会出现重复边缘。
                D3D11Interop.VideoProcessorSetStreamSourceRect(
                    _videoContextPtr, _processor, 0, 1,
                    new D3D11Rect { Left = 0, Top = 0, Right = width, Bottom = height });

                var stream = new D3D11VideoProcessorStream
                {
                    Enable = 1,
                    OutputIndex = 0,
                    InputFrameOrField = 0,
                    PastFrames = 0,
                    FutureFrames = 0,
                    ppPastFrames = IntPtr.Zero,
                    pInputSurface = inputView,
                    ppFutureFrames = IntPtr.Zero,
                };

                D3D11Interop.VideoProcessorBlt(_videoContextPtr, _processor, outputView, 0, stream);
                D3D11Interop.Flush(_contextPtr);

                // 移交一份引用给调用方；本类保留自己那一份供下帧复用。
                D3D11Interop.AddRef(_outputTexture);
                return _outputTexture;
            }
            catch (Exception ex)
            {
                failure = ex;
                return IntPtr.Zero;
            }
            finally
            {
                if (inputView != IntPtr.Zero)
                    D3D11Interop.Release(inputView);
                if (outputView != IntPtr.Zero)
                    D3D11Interop.Release(outputView);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;

            ReleaseProcessor();

            if (_outputTexture != IntPtr.Zero)
            {
                D3D11Interop.Release(_outputTexture);
                _outputTexture = IntPtr.Zero;
            }

            if (_videoContextPtr != IntPtr.Zero)
                D3D11Interop.Release(_videoContextPtr);
            if (_videoDevicePtr != IntPtr.Zero)
                D3D11Interop.Release(_videoDevicePtr);
        }
    }
}
