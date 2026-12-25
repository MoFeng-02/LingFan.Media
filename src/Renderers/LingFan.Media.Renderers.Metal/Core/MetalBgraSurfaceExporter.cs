using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// 把 Metal GPU 纹理帧或软件帧渲染到一块新建的 BGRA8 IOSurface，供外部 UI 合成器直接导入采样。
/// </summary>
/// <remarks>
/// <para>每次导出分配独立的 IOSurface 与 MTLTexture，GPU 渲染命令完成后才返回；调用方取得
/// IOSurface 的一个 +1 引用，可将它交给 AwAUI / Avalonia 等消费方并在用尽后释放。</para>
/// <para>输入帧不被接管；GPU 输入帧的 MTLTexture 必须来自与本导出器相同的 MTLDevice。</para>
/// <para>全部调用仅在 macOS / iOS 运行时经 Apple 原生接口执行，未在其它平台实例化。</para>
/// </remarks>
internal sealed class MetalBgraSurfaceExporter : IDisposable
{
    private readonly nint _device;
    private readonly nint _queue;
    private readonly MetalShaderPipeline _pipeline;
    private readonly ILogger? _logger;
    private bool _disposed;

    /// <summary>
    /// 初始化 <see cref="MetalBgraSurfaceExporter"/> 的新实例。
    /// </summary>
    /// <param name="device">MTLDevice*（本类另取引用，调用方保留原所有权）。</param>
    /// <param name="logger">日志器（可为 null）。</param>
    internal MetalBgraSurfaceExporter(nint device, ILogger? logger = null)
    {
        if (device == nint.Zero)
            throw new ArgumentException("Metal 设备句柄为空。", nameof(device));

        _logger = logger;
        _device = AppleRuntime.objc_retain(device);
        try
        {
            _queue = AppleRuntime.objc_msgSend(_device, AppleRuntime.Sel("newCommandQueue"));
            if (_queue == nint.Zero)
                throw new InvalidOperationException("Metal 导出器：newCommandQueue 返回 null。");
            _pipeline = new MetalShaderPipeline(_device, _queue, logger);
        }
        catch
        {
            if (_queue != nint.Zero)
            {
                AppleRuntime.objc_release(_queue);
                _queue = nint.Zero;
            }
            AppleRuntime.objc_release(_device);
            _device = nint.Zero;
            throw;
        }
    }

    /// <summary>
    /// 将一帧 GPU 纹理渲染为 BGRA8 IOSurface。
    /// </summary>
    /// <param name="gpu">GPU 纹理帧（仅支持 <see cref="MetalIOSurfaceTextureResource"/>）。</param>
    /// <param name="ioSurface">成功时输出的 IOSurfaceRef（+1，调用方负责 CFRelease）。</param>
    /// <param name="width">输出像素宽。</param>
    /// <param name="height">输出像素高。</param>
    /// <param name="failure">失败原因（成功为 null）。</param>
    /// <returns>导出成功返回 true；否则返回 false 且输出句柄为 0。</returns>
    /// <param name="signalEvent">可选：渲染命令完成前发信的 MTLSharedEvent（0 表示不发信）。</param>
    /// <param name="signalValue">时间线发信值。</param>
    internal bool TryExport(IGpuTextureResource gpu, out nint ioSurface, out int width, out int height, out Exception? failure,
        nint signalEvent = 0, ulong signalValue = 0)
    {
        ioSurface = nint.Zero;
        width = 0;
        height = 0;
        failure = null;
        if (_disposed)
        {
            failure = new ObjectDisposedException(nameof(MetalBgraSurfaceExporter));
            return false;
        }
        if (gpu is not MetalIOSurfaceTextureResource imported)
        {
            failure = new NotSupportedException(
                $"Metal 导出器只支持 IOSurface 导入纹理，收到 {gpu.GetType().Name}。");
            return false;
        }

        int sourceWidth = imported.Width;
        int sourceHeight = imported.Height;
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            failure = new ArgumentException($"Metal 帧尺寸无效：{sourceWidth}x{sourceHeight}。");
            return false;
        }

        bool ok = TryExportCore(sourceWidth, sourceHeight,
            texture => _pipeline.RenderGpuToTexture(
                imported, sourceWidth, sourceHeight, AspectRatioMode.Fill, texture, signalEvent, signalValue),
            out ioSurface, out int outWidth, out int outHeight, out failure);
        width = outWidth;
        height = outHeight;
        return ok;
    }

    /// <summary>
    /// 将一帧软件帧上传并渲染为 BGRA8 IOSurface。
    /// </summary>
    /// <param name="sw">软件帧（RGBA/BGRA/RGB24/YUV/NV12/NV21）。</param>
    /// <param name="ioSurface">成功时输出的 IOSurfaceRef（+1，调用方负责 CFRelease）。</param>
    /// <param name="width">输出像素宽。</param>
    /// <param name="height">输出像素高。</param>
    /// <param name="failure">失败原因（成功为 null）。</param>
    /// <returns>导出成功返回 true；否则返回 false 且输出句柄为 0。</returns>
    /// <param name="signalEvent">可选：渲染命令完成前发信的 MTLSharedEvent（0 表示不发信）。</param>
    /// <param name="signalValue">时间线发信值。</param>
    internal bool TryExportSoftware(ISoftwareFrameResource sw, out nint ioSurface, out int width, out int height, out Exception? failure,
        nint signalEvent = 0, ulong signalValue = 0)
    {
        ioSurface = nint.Zero;
        width = 0;
        height = 0;
        failure = null;
        if (_disposed)
        {
            failure = new ObjectDisposedException(nameof(MetalBgraSurfaceExporter));
            return false;
        }
        if (sw is null)
        {
            failure = new ArgumentNullException(nameof(sw));
            return false;
        }

        int sourceWidth = sw.Width;
        int sourceHeight = sw.Height;
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            failure = new ArgumentException($"软件帧尺寸无效：{sourceWidth}x{sourceHeight}。");
            return false;
        }

        bool ok = TryExportCore(sourceWidth, sourceHeight,
            texture => _pipeline.RenderSoftwareToTexture(
                sw, sourceWidth, sourceHeight, AspectRatioMode.Fill, texture, signalEvent, signalValue),
            out ioSurface, out int outWidth, out int outHeight, out failure);
        width = outWidth;
        height = outHeight;
        return ok;
    }

    private bool TryExportCore(int width, int height, Action<nint> render,
        out nint ioSurface, out int outWidth, out int outHeight, out Exception? failure)
    {
        ioSurface = nint.Zero;
        outWidth = 0;
        outHeight = 0;
        failure = null;

        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        nint surface = nint.Zero;
        nint texture = nint.Zero;
        try
        {
            surface = AppleRuntime.CreateBgraIOSurface(width, height, out _);

            nint descriptor = AppleRuntime.objc_msgSendTexture2DDescriptor(
                AppleRuntime.Class("MTLTextureDescriptor"),
                AppleRuntime.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                MetalConstants.BGRA8Unorm, (nuint)width, (nuint)height, (byte)0);
            if (descriptor == nint.Zero)
                throw new InvalidOperationException("MTLTextureDescriptor 创建失败。");
            AppleRuntime.objc_msgSend(
                descriptor,
                AppleRuntime.Sel("setUsage:"),
                MetalConstants.TextureUsageShaderRead | MetalConstants.TextureUsageRenderTarget);
            AppleRuntime.objc_msgSend(descriptor, AppleRuntime.Sel("setStorageMode:"), MetalConstants.StorageModeShared);

            texture = AppleRuntime.objc_msgSend(
                _device,
                AppleRuntime.Sel("newTextureWithDescriptor:iosurface:plane:"),
                descriptor, surface, (nuint)0);
            if (texture == nint.Zero)
                throw new InvalidOperationException(
                    $"Metal 无法创建 {width}x{height} BGRA8 IOSurface 渲染目标纹理。");

            render(texture);

            ioSurface = surface;
            outWidth = width;
            outHeight = height;
            surface = nint.Zero;
            return true;
        }
        catch (Exception ex)
        {
            failure = ex;
            return false;
        }
        finally
        {
            if (texture != nint.Zero)
                AppleRuntime.objc_release(texture);
            if (surface != nint.Zero)
                AppleRuntime.CFRelease(surface);
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>释放命令队列、着色管线与设备引用。</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _pipeline.Dispose();
        if (_queue != nint.Zero)
        {
            AppleRuntime.objc_release(_queue);
        }
        if (_device != nint.Zero)
        {
            AppleRuntime.objc_release(_device);
        }
        _logger?.LogDebug("Metal BGRA IOSurface 导出器已释放");
    }
}
