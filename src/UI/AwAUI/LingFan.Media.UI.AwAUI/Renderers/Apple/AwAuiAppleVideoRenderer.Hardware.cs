using AwAUI.Graphics.Interop;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.Metal;

namespace LingFan.Media.UI.AwAUI;

// 硬件帧路径：Metal 纹理 → BGRA8 IOSurface（GPU 内完成）→ AwAUI ImportTexture。
// 不调用 ReadbackToCpu；无法导出或没有 GPU 互操作时由 CPU 回读位图兜底。
public sealed partial class AwAuiAppleVideoRenderer
{
    /// <summary>处理一帧 GPU 纹理资源：Metal 互操作可用且导出成功走导入，否则以 CPU 回读位图兜底。</summary>
    private bool PresentGpuFrame(VideoFrame frame, IGpuTextureResource gpu)
    {
        Interlocked.Increment(ref _hardwareFramesSeen);
        int width = gpu.Width > 0 ? gpu.Width : frame.Width;
        int height = gpu.Height > 0 ? gpu.Height : frame.Height;

        bool interopActive;
        try
        {
            interopActive = _interop is { IsAvailable: true };
        }
        catch (Exception)
        {
            interopActive = false;
        }

        if (interopActive
            && gpu.ApiType == GPUApiType.Metal
            && TryQueueHardwareExport(gpu, width, height))
        {
            return true;
        }

        return PresentGpuReadback(gpu, width, height);
    }

    private bool TryQueueHardwareExport(IGpuTextureResource gpu, int width, int height)
    {
        MetalBgraSurfaceExporter? exporter = GetOrCreateExporter();
        if (exporter is null)
            return false;

        nint surface;
        int exportedWidth;
        int exportedHeight;
        Exception? failure;
        bool ok;
        try
        {
            ok = exporter.TryExport(gpu, out surface, out exportedWidth, out exportedHeight, out failure);
        }
        catch (Exception ex)
        {
            ok = false;
            surface = nint.Zero;
            exportedWidth = 0;
            exportedHeight = 0;
            failure = ex;
        }

        if (!ok || surface == nint.Zero)
        {
            if (surface != nint.Zero)
                ReleaseSurface(surface);
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(failure ?? new InvalidOperationException("Metal IOSurface 导出返回空句柄。"));
            return false;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                ReleaseSurface(surface);
                return false;
            }

            if (_hasPendingHardware)
            {
                nint oldSurface = _pendingSurface;
                _pendingSurface = nint.Zero;
                _hasPendingHardware = false;
                ReleaseSurface(oldSurface);
                Interlocked.Increment(ref _pendingDroppedFrames);
            }

            _pendingSurface = surface;
            _pendingWidth = exportedWidth > 0 ? exportedWidth : width;
            _pendingHeight = exportedHeight > 0 ? exportedHeight : height;
            _hasPendingHardware = true;
        }

        Interlocked.Increment(ref _hardwareExported);
        return true;
    }

    private MetalBgraSurfaceExporter? GetOrCreateExporter()
    {
        if (_exporter is not null)
            return _exporter;
        if (_exporterUnavailable)
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            return null;
        }

        IGpuDeviceContext? context = _gpuContext;
        if (context is null
            || context.ApiType != GPUApiType.Metal
            || context.DeviceHandle == IntPtr.Zero)
        {
            _exporterUnavailable = true;
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new InvalidOperationException(
                "未提供就绪的 Metal 设备上下文（IGpuDeviceContext），无法执行 GPU-only 转换。"));
            return null;
        }

        try
        {
            _exporter = new MetalBgraSurfaceExporter(context.DeviceHandle, _logger);
            return _exporter;
        }
        catch (Exception ex)
        {
            _exporterUnavailable = true;
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(ex);
            return null;
        }
    }

    /// <summary>UI/渲染线程：取出待处理 IOSurface，导入到 AwAUI 并发布到 GpuSurface。</summary>
    private void TickHardwarePending()
    {
        bool hasPending;
        nint surface = nint.Zero;
        int width = 0;
        int height = 0;

        lock (_gate)
        {
            hasPending = _hasPendingHardware;
            if (hasPending)
            {
                surface = _pendingSurface;
                width = _pendingWidth;
                height = _pendingHeight;
                _pendingSurface = nint.Zero;
                _hasPendingHardware = false;
            }
        }

        if (!hasPending)
            return;

        GpuInteropFeature? interop = _interop;
        if (interop is null)
        {
            ReleaseSurface(surface);
            Interlocked.Increment(ref _importFailures);
            return;
        }

        ImportedGpuTexture? imported;
        try
        {
            var desc = new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.IOSurface,
                Handle = surface,
                Width = width,
                Height = height,
                Format = ExternalGpuPixelFormat.Bgra8Unorm,
                TopLeftOrigin = true,
                IsPremultiplied = true,
                // 导入成功后由 AwAUI 的导入纹理负责 CFRelease；失败时句柄仍归本类释放。
                OwnsHandle = true,
            };
            imported = interop.ImportTexture(desc);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(ex);
            ReleaseSurface(surface);
            return;
        }

        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    imported.Dispose();
                    return;
                }

                ImportedGpuTexture? old = _currentHardware;
                _surface.Present(imported, s_hardwareSync);
                _currentHardware = imported;
                if (old is not null)
                    _retiredImported.Enqueue(old);
            }
            Interlocked.Increment(ref _gpuImportedPresented);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(ex);
            DisposeImportedQuietly(imported);
        }
    }
}
