using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;
using WinGrid = Microsoft.UI.Xaml.Controls.Grid;

namespace LingFan.Media.UI.Maui.Platforms.Windows;

/// <summary>
/// Windows 平台视图：一个 <see cref="Grid"/> 里装 Win2D 的 <see cref="CanvasControl"/>，
/// 并把「这块画布」以 <see cref="IMauiRenderSurface"/> 的身份交给渲染器。
/// </summary>
/// <remarks>
/// <para><b>为什么是 <see cref="CanvasControl"/> 而不是 SwapChainPanel</b>：
/// <c>CanvasControl</c> 的渲染目标是 <c>SurfaceImageSource</c>——由 XAML 合成器直接合成的位图表面，
/// 因此视频区域与其它 XAML 内容可以自由叠加（无空域）。而 <c>SwapChainPanel</c> 是独立合成表面，
/// 官方明确「能叠在外部内容下面的只有其它外部内容和窗口背景」，任何 XAML 内容都无法覆盖它。</para>
/// <para><b>为什么自建 <see cref="CanvasDevice"/> 而不用 <c>CanvasDevice.GetSharedDevice()</c></b>：
/// 零拷贝要求「解码出的纹理」与「绘制用的设备」是同一个 D3D11 设备——
/// D2D 的 <c>CreateBitmapFromDxgiSurface</c> 硬性要求该 DXGI surface 由创建 D2D 设备的同一 D3D11 设备创建。
/// 共享设备（Win2D 自己创的那个）与解码器无关，用它包解码纹理必失败。
/// 故这里从 <see cref="IGpuDeviceContext.SharedDevice"/>（就是解码器在用的 ID3D11Device）反推 CanvasDevice。</para>
/// <para><b>拿不到共享设备时的行为</b>：不设置 <c>CustomDevice</c>（Win2D 用自建共享设备），
/// 此时零拷贝渲染器会在 <c>Attach</c> 阶段自报不支持并回退——不静默降级成「看起来能播但其实是错的路径」。</para>
/// <para><b>为什么是 public</b>：它出现在 <see cref="VideoViewHandler"/>（public）的泛型参数与
/// <c>CreatePlatformView</c> 返回类型上，可访问性必须不低于 handler（CS0050/CS0051）。</para>
/// <para>AOT 兼容：sealed、无反射；WinRT 对象经 <c>MarshalInspectable</c> 显式转换。</para>
/// </remarks>
public sealed partial class MauiVideoPlatformView : WinGrid, IMauiRenderSurface
{
    private readonly CanvasControl _canvas;
    private readonly CanvasDevice? _device;
    private readonly bool _ownsDevice;
    private readonly ILogger? _logger;

    /// <summary>初始化 <see cref="MauiVideoPlatformView"/> 的新实例。</summary>
    /// <param name="gpuContext">共享 GPU 设备上下文（可为 null：表示宿主未注册 GPU 设备）。</param>
    /// <param name="logger">日志（可为 null）。</param>
    public MauiVideoPlatformView(IGpuDeviceContext? gpuContext, ILogger? logger)
    {
        _logger = logger;
        _canvas = new CanvasControl();

        if (gpuContext is { SharedDevice: not null })
        {
            try
            {
                _device = CreateCanvasDevice(gpuContext.DeviceHandle);
                if (_device is not null)
                {
                    // 必须在控件加载前设置：控件一旦创建设备，CustomDevice 就不再被采纳。
                    _canvas.CustomDevice = _device;
                    _canvas.UseSharedDevice = false;
                    _ownsDevice = true;
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "从共享 D3D11 设备创建 CanvasDevice 失败，Win2D 将使用自建设备（零拷贝路径不可用）。");
            }
        }
        else
        {
            logger?.LogInformation("宿主未提供共享 GPU 设备，Win2D 使用自建设备（零拷贝路径不可用）。");
        }

        Children.Add(_canvas);

        // 尺寸变化只更新像素尺寸，重绘由渲染器在 Present 后主动请求。
        _canvas.SizeChanged += OnCanvasSizeChanged;
        _canvas.Loaded += (_, _) => logger?.LogInformation(
            "Win2D CanvasControl 已加载：{CW:F1}x{CH:F1}，ReadyToDraw={Ready}，共享设备={Shared}。",
            _canvas.ActualWidth, _canvas.ActualHeight, _canvas.ReadyToDraw, _device is not null);
    }

    /// <inheritdoc/>
    object IMauiRenderSurface.Canvas => _canvas;

    /// <inheritdoc/>
    public int PixelWidth { get; private set; }

    /// <inheritdoc/>
    public int PixelHeight { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// 显式实现而非 public 属性：<see cref="UIElement.Scale"/> 是 WinUI 自带的变换缩放，
    /// 同名 public 成员会构成成员隐藏（CS0108）。两者语义不同（那个是元素变换，这个是 DPI 密度）。
    /// </remarks>
    float IMauiRenderSurface.Scale => GetScale();

    /// <inheritdoc/>
    public AspectRatioMode AspectRatio { get; set; } = AspectRatioMode.Uniform;

    /// <inheritdoc/>
    /// <remarks>
    /// Windows 上恒为 true：Win2D <see cref="CanvasControl"/> 的绘制面由 XAML 合成器分配，
    /// 不存在「原生窗口异步就绪」这一阶段——控件一加载就能画（未加载时 Present 会被渲染器自行丢弃）。
    /// </remarks>
    public bool IsAvailable => true;

    /// <inheritdoc/>
    /// <remarks>
    /// <see cref="RenderHandleType.None"/>：Windows 走「画布通道」——渲染器经 <see cref="IMauiRenderSurface.Canvas"/>
    /// 拿到 <see cref="CanvasControl"/>，把帧画进它的绘制会话，不涉及任何原生窗口句柄。
    /// </remarks>
    public RenderHandleType HandleType => RenderHandleType.None;

    /// <inheritdoc/>
    /// <remarks>画布通道下无原生句柄可交出，恒为 0；渲染器不得读取。</remarks>
    public nint NativeHandle => 0;

    /// <inheritdoc/>
    /// <remarks>
    /// 永不触发（<see cref="IsAvailable"/> 恒 true，没有「就绪/失效」的状态迁移）。
    /// 用显式访问器而不是事件字段：后者在从未 raise 时会触发 CS0067（本仓警告即错误）。
    /// </remarks>
    public event EventHandler? AvailabilityChanged
    {
        add { _ = value; }
        remove { _ = value; }
    }

    /// <inheritdoc/>
    public void RequestRedraw()
    {
        // Invalidate 只能在 UI 线程调；渲染线程投递时必须编组。
        // 注意：不能用方法组 _canvas.Invalidate 直接传给 TryEnqueue——CsWinRT 为该委托建 marshaler 时
        // 会在 AsValue 上抛 InvalidCastException，必须包成 lambda 再投递。
        if (_canvas.DispatcherQueue.HasThreadAccess)
        {
            _canvas.Invalidate();
            return;
        }

        try
        {
            _canvas.DispatcherQueue.TryEnqueue(() => _canvas.Invalidate());
        }
        catch (Exception ex)
        {
            // 编组失败不能把异常抛回渲染线程（会打断 Present 的帧流）。
            // 退回 MAUI 自己的主线程调度器，它是另一条投递通道。
            _logger?.LogDebug(ex, "DispatcherQueue 投递重绘失败，改用 MAUI 主线程调度器。");
            Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(_canvas.Invalidate);
        }
    }

    /// <summary>释放 Win2D 设备（自建时才释放；共享设备不归本视图所有）。</summary>
    public void ReleaseDevice()
    {
        _canvas.SizeChanged -= OnCanvasSizeChanged;
        if (_ownsDevice)
        {
            _device?.Dispose();
        }
    }

    /// <summary>
    /// 从共享 <c>ID3D11Device</c> 反推 Win2D 的 <see cref="CanvasDevice"/>。
    /// </summary>
    /// <param name="d3d11DevicePtr">裸 <c>ID3D11Device*</c>。</param>
    /// <returns>包装后的 CanvasDevice；无法包装时返回 null。</returns>
    /// <remarks>
    /// 链路：先对 <c>ID3D11Device</c> QueryInterface 得 <c>IDXGIDevice</c>，
    /// 经 <c>CreateDirect3D11DeviceFromDXGIDevice</c>（d3d11.dll 导出）得 <c>IInspectable*</c>，
    /// 用 <c>MarshalInspectable&lt;IDirect3DDevice&gt;.FromAbi</c> 转 WinRT 投影，
    /// 最后交给 <c>CanvasDevice.CreateFromDirect3D11Device</c>。
    /// 中间两个 COM 引用在拿到投影对象后即可释放（投影对象自己持有一份）。
    /// </remarks>
    private static unsafe CanvasDevice? CreateCanvasDevice(IntPtr d3d11DevicePtr)
    {
        if (d3d11DevicePtr == IntPtr.Zero)
            return null;

        // 本项目不引用 Renderers.D3D11，无法借用其手写 vtable；这里直接走标准 COM 的
        // IUnknown::QueryInterface（vtable 槽位 0），布局与 ID3D11Device 的 IUnknown 头一致。
        IntPtr dxgiDevice = QueryInterface(d3d11DevicePtr, DxgiDeviceIid);
        if (dxgiDevice == IntPtr.Zero)
            return null;

        IntPtr inspectable = IntPtr.Zero;
        try
        {
            int hr = Direct3D11Interop.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out inspectable);
            if (hr < 0 || inspectable == IntPtr.Zero)
                return null;

            var direct3DDevice = MarshalInspectable<IDirect3DDevice>.FromAbi(inspectable);
            return CanvasDevice.CreateFromDirect3D11Device(direct3DDevice);
        }
        finally
        {
            if (inspectable != IntPtr.Zero)
                Marshal.Release(inspectable);
            Marshal.Release(dxgiDevice);
        }
    }

    /// <summary>IDXGIDevice 的 IID（Windows SDK <c>shared/dxgi.h</c>）。</summary>
    private static readonly Guid DxgiDeviceIid = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    /// <summary>标准 COM <c>IUnknown::QueryInterface</c>（vtable 槽位 0）。</summary>
    /// <param name="comPtr">源 COM 指针。</param>
    /// <param name="iid">目标接口 IID。</param>
    /// <returns>成功时为目标接口指针（引用计数 +1，调用方负责 Release）；失败返回 <see cref="IntPtr.Zero"/>。</returns>
    private static unsafe IntPtr QueryInterface(IntPtr comPtr, Guid iid)
    {
        // IUnknown 的 QueryInterface 是 vtable 第 0 槽：*(vtbl + 0 * sizeof(void*))。
        void** vtable = *(void***)comPtr;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[0];
        IntPtr result = IntPtr.Zero;
        int hr = fn(comPtr, &iid, &result);
        return hr < 0 ? IntPtr.Zero : result;
    }

    private float GetScale()
    {
        try
        {
            var root = _canvas.XamlRoot;
            return root is { RasterizationScale: > 0 } ? (float)root.RasterizationScale : 1f;
        }
        catch (Exception)
        {
            // XamlRoot 在控件未挂到窗口树时访问会抛异常：此时按 1x 处理，尺寸就绪后会再算。
            return 1f;
        }
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _logger?.LogDebug("Win2D CanvasControl 尺寸变化：{W:F1}x{H:F1}。", e.NewSize.Width, e.NewSize.Height);
        float scale = GetScale();
        PixelWidth = Math.Max(0, (int)Math.Round(e.NewSize.Width * scale));
        PixelHeight = Math.Max(0, (int)Math.Round(e.NewSize.Height * scale));
    }
}
