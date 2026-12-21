using System.Numerics;
using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.D3D11;
using Microsoft.Graphics.Canvas;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace LingFan.Media.UI.Maui.Platforms.Windows.Presenters;

// Win2DVideoRenderer 的硬解帧段与绘制段：GPU 纹理导入 + UI 线程绘制。
// 软件帧转换在 Win2DVideoRenderer.Software.cs，骨架在 Win2DVideoRenderer.cs。
public sealed partial class Win2DVideoRenderer
{
    /// <summary>
    /// 硬解帧转换：把 D3D11 纹理在 GPU 内转成 BGRA，交出纹理指针（不带任何共享机制）。
    /// </summary>
    /// <param name="gpuTexture">GPU 帧资源（NV12 纹理 + 切片索引）。</param>
    /// <param name="videoFrame">外层视频帧（提供尺寸与旋转）。</param>
    /// <returns>待绘制帧；无法处理时返回 null。</returns>
    /// <remarks>
    /// <para><b>只支持 D3D11</b>：Win2D 是 Direct2D 之上的库，只能消费 D3D11 纹理。
    /// 其它 API（Vulkan/Metal/GL）的纹理在 Windows 上的 MAUI 宿主里没有直通路径，
    /// 此时返回 null 让帧被跳过——而不是静默画错。</para>
    /// <para><b>同设备前提</b>：转换器用 <see cref="IGpuDeviceContext"/> 的裸设备句柄，
    /// 与解码器是同一个 <c>ID3D11Device</c>（这正是 <c>AddD3D11Renderer</c> 把共享设备
    /// 注入 DI 的原因）。跨设备纹理在这里会转换失败，由失败计数触发回退。</para>
    /// </remarks>
    private PendingFrame? ConvertGpuFrame(IGpuTextureResource gpuTexture, VideoFrame videoFrame)
    {
        if (gpuTexture.ApiType != GPUApiType.D3D11)
        {
            _logger?.LogWarning(
                "Win2D 渲染器只支持 D3D11 纹理，收到 {Api}（本帧跳过）。", gpuTexture.ApiType);
            return null;
        }

        if (_gpuContext is null || _gpuContext.DeviceHandle == IntPtr.Zero || _gpuContext.ContextHandle == IntPtr.Zero)
        {
            _logger?.LogWarning("宿主未提供共享 D3D11 设备，无法渲染硬解帧（本帧跳过）。");
            return null;
        }

        int width = videoFrame.Width;
        int height = videoFrame.Height;
        if (width <= 0 || height <= 0)
        {
            _logger?.LogWarning("硬解帧尺寸无效（{W}x{H}），本帧跳过。", width, height);
            return null;
        }

        BgraGpuConverter? converter;
        lock (_gate)
        {
            if (_disposed)
                return null;

            if (_gpuConverter is null)
            {
                try
                {
                    _gpuConverter = new BgraGpuConverter(
                        _gpuContext.DeviceHandle, _gpuContext.ContextHandle, _logger);
                }
                catch (NotSupportedException ex)
                {
                    // 设备不支持视频处理器：记一次并让帧被跳过，由失败阈值决定是否整体回退。
                    _logger?.LogWarning(ex, "创建 NV12 到 BGRA 的 GPU 转换器失败（本帧跳过）。");
                    OnFailure(ex);
                    return null;
                }
            }

            converter = _gpuConverter;
        }

        IntPtr texture = converter.Convert(
            gpuTexture.NativeTextureHandle, gpuTexture.SubresourceIndex, width, height, out var failure);

        if (texture == IntPtr.Zero)
        {
            if (failure is not null)
                OnFailure(failure);
            return null;
        }

        return PendingFrame.FromGpuTexture(texture, width, height, videoFrame.RotationDegrees);
    }

    /// <summary>
    /// UI 线程绘制：把待绘制帧包成 <c>CanvasBitmap</c> 并按适配方式画到画布。
    /// </summary>
    /// <param name="ds">绘制会话（由 <c>CanvasControl.Draw</c> 提供）。</param>
    /// <param name="canvas">画布（作为 <c>ICanvasResourceCreator</c> 用于创建位图）。</param>
    /// <param name="pending">待绘制帧。</param>
    /// <remarks>
    /// <para><b>位图每帧重建</b>：<c>CanvasBitmap</c> 不能在管线线程创建，
    /// 而 <see cref="PendingFrame"/> 每帧都是新的像素/纹理，故只能在绘制回调里现场包装。
    /// 包装本身是零拷贝（内部只做 <c>CreateBitmapFromDxgiSurface</c>），代价是一次 COM 调用。</para>
    /// <para><b>旋转在 GPU 内完成</b>：用绘制会话的变换矩阵绕画面中心旋转，
    /// 不做任何像素搬运。</para>
    /// </remarks>
    private void DrawPending(
        CanvasDrawingSession ds, Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl canvas, PendingFrame pending)
    {
        CanvasBitmap? bitmap = null;
        try
        {
            bitmap = pending.IsGpu
                ? CreateBitmapFromTexture(canvas, pending.GpuTexture)
                : CanvasBitmap.CreateFromBytes(
                    canvas, pending.Buffer, pending.Width, pending.Height,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized);

            if (bitmap is null)
            {
                _logger?.LogWarning(
                    "无法把帧包成 D2D 位图（GPU 帧={IsGpu}，{W}x{H}），本帧跳过。",
                    pending.IsGpu, pending.Width, pending.Height);
                return;
            }

            DrawBitmap(ds, canvas, bitmap, pending.Width, pending.Height, pending.RotationDegrees);
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    /// <summary>把 D3D11 纹理零拷贝包成 <c>CanvasBitmap</c>。</summary>
    /// <param name="canvas">画布（<c>ICanvasResourceCreator</c>）。</param>
    /// <param name="texturePtr"><c>ID3D11Texture2D*</c>。</param>
    /// <returns>D2D 位图；失败返回 null。</returns>
    private CanvasBitmap? CreateBitmapFromTexture(
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl canvas, IntPtr texturePtr)
    {
        IntPtr dxgiSurface = D3D11Interop.QueryInterface(texturePtr, D3D11Interop.IID_IDXGISurface);
        if (dxgiSurface == IntPtr.Zero)
        {
            _logger?.LogWarning("纹理无法 QueryInterface 到 IDXGISurface（纹理指针=0x{Ptr:X}）。", texturePtr);
            return null;
        }

        IntPtr surfaceInspectable = IntPtr.Zero;
        try
        {
            int hr = Direct3D11Interop.CreateDirect3D11SurfaceFromDXGISurface(dxgiSurface, out surfaceInspectable);
            if (hr < 0 || surfaceInspectable == IntPtr.Zero)
            {
                _logger?.LogWarning("CreateDirect3D11SurfaceFromDXGISurface 失败（HRESULT=0x{Hr:X8}）。", hr);
                return null;
            }

            var surface = MarshalInspectable<IDirect3DSurface>.FromAbi(surfaceInspectable);
            return CanvasBitmap.CreateFromDirect3D11Surface(canvas, surface);
        }
        finally
        {
            if (surfaceInspectable != IntPtr.Zero)
                Marshal.Release(surfaceInspectable);
            Marshal.Release(dxgiSurface);
        }
    }

    /// <summary>按适配方式与旋转角度把位图画到画布。</summary>
    /// <param name="ds">绘制会话。</param>
    /// <param name="canvas">画布（提供目标尺寸）。</param>
    /// <param name="bitmap">源位图。</param>
    /// <param name="sourceWidth">源宽。</param>
    /// <param name="sourceHeight">源高。</param>
    /// <param name="rotationDegrees">旋转角度（0/90/180/270）。</param>
    private void DrawBitmap(
        CanvasDrawingSession ds,
        Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl canvas,
        CanvasBitmap bitmap,
        int sourceWidth,
        int sourceHeight,
        int rotationDegrees)
    {
        float canvasWidth = (float)canvas.ActualWidth;
        float canvasHeight = (float)canvas.ActualHeight;
        if (canvasWidth <= 0f || canvasHeight <= 0f)
        {
            _logger?.LogWarning(
                "画布尺寸为零（{CW:F1}x{CH:F1}），无法绘制：说明 CanvasControl 尚未完成布局。",
                canvasWidth, canvasHeight);
            return;
        }

        bool swapped = rotationDegrees is 90 or 270;
        // 旋转后「显示出来的」宽高：90/270 度时宽高互换。
        float displayWidth = swapped ? sourceHeight : sourceWidth;
        float displayHeight = swapped ? sourceWidth : sourceHeight;
        if (displayWidth <= 0f || displayHeight <= 0f)
            return;

        var (fitWidth, fitHeight) = Fit(displayWidth, displayHeight, canvasWidth, canvasHeight, _surface?.AspectRatio ?? AspectRatioMode.Uniform);

        // 绘制用的是「旋转前」的位图尺寸：90/270 度时把适配后的宽高再换回来。
        float drawWidth = swapped ? fitHeight : fitWidth;
        float drawHeight = swapped ? fitWidth : fitHeight;

        float centerX = canvasWidth / 2f;
        float centerY = canvasHeight / 2f;
        var dest = new global::Windows.Foundation.Rect(
            centerX - (drawWidth / 2f), centerY - (drawHeight / 2f), drawWidth, drawHeight);

        if (rotationDegrees == 0)
        {
            ds.DrawImage(bitmap, dest, new global::Windows.Foundation.Rect(0, 0, sourceWidth, sourceHeight));
            return;
        }

        float radians = rotationDegrees * (MathF.PI / 180f);
        var saved = ds.Transform;
        ds.Transform = Matrix3x2.CreateRotation(radians, new Vector2(centerX, centerY)) * saved;
        try
        {
            ds.DrawImage(bitmap, dest, new global::Windows.Foundation.Rect(0, 0, sourceWidth, sourceHeight));
        }
        finally
        {
            ds.Transform = saved;
        }
    }

    /// <summary>按适配方式计算画面在画布内的尺寸。</summary>
    /// <param name="sourceWidth">画面宽。</param>
    /// <param name="sourceHeight">画面高。</param>
    /// <param name="canvasWidth">画布宽。</param>
    /// <param name="canvasHeight">画布高。</param>
    /// <param name="mode">适配方式。</param>
    /// <returns>适配后的宽高。</returns>
    private static (float Width, float Height) Fit(
        float sourceWidth, float sourceHeight, float canvasWidth, float canvasHeight, AspectRatioMode mode)
    {
        float scaleX = canvasWidth / sourceWidth;
        float scaleY = canvasHeight / sourceHeight;

        float scale = mode switch
        {
            // Fill：拉伸铺满，忽略宽高比。
            AspectRatioMode.Fill => float.NaN,
            // Uniform：完整可见（信箱/邮筒）。
            AspectRatioMode.Uniform => MathF.Min(scaleX, scaleY),
            // UniformToFill：铺满并裁掉溢出部分。
            AspectRatioMode.UniformToFill => MathF.Max(scaleX, scaleY),
            _ => MathF.Min(scaleX, scaleY),
        };

        if (float.IsNaN(scale))
            return (canvasWidth, canvasHeight);

        return (sourceWidth * scale, sourceHeight * scale);
    }
}
