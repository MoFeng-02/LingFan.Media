using System.Runtime.InteropServices;
using AwAUI.Graphics.Interop;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.D3D11;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// 硬解 GPU 帧路径：D3D11 VideoProcessor（GPU 内转 BGRA）→ DXGI 共享 NT 句柄 → AwAUI ImportTexture。
// 全部在共享 D3D11 设备上完成；不调用 ReadbackToCpu。
public sealed partial class AwAuiWindowsVideoRenderer
{
    private bool _firstImportLogged;

    /// <summary>处理一帧 GPU 纹理资源：GPU 互操作可用且转换成功走导入路径，否则以 CPU 回读位图兜底。</summary>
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
            && gpu.ApiType == GPUApiType.D3D11
            && TryQueueHardwareExport(gpu, width, height))
        {
            return true;
        }

        return PresentGpuReadback(gpu, width, height);
    }

    /// <summary>把硬解帧经 D3D11 VideoProcessor 转成 BGRA，并把共享 NT 句柄放入单槽待处理位。</summary>
    private bool TryQueueHardwareExport(IGpuTextureResource gpu, int width, int height)
    {
        if (gpu.NativeTextureHandle == IntPtr.Zero || width <= 0 || height <= 0)
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new ArgumentException("硬解帧纹理句柄或尺寸无效。"));
            return false;
        }

        if (gpu.Format is not (MediaPixelFormat.NV12 or MediaPixelFormat.P010))
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new NotSupportedException(
                $"D3D11 VideoProcessor 导出只支持 NV12/P010，收到 {gpu.Format}。"));
            return false;
        }

        D3D11Nv12ToRgbaConverter? converter = GetOrCreateConverter();
        if (converter is null)
            return false;

        IntPtr handle = IntPtr.Zero;
        IntPtr texture = IntPtr.Zero;
        Exception? failure = null;
        bool ok;
        try
        {
            ok = converter.TryConvert(
                gpu.NativeTextureHandle, gpu.SubresourceIndex, width, height,
                out handle, out texture, out failure);
        }
        catch (Exception ex)
        {
            ok = false;
            failure = ex;
        }

        if (!ok || handle == IntPtr.Zero || texture == IntPtr.Zero)
        {
            if (texture != IntPtr.Zero)
                Marshal.Release(texture);
            if (handle != IntPtr.Zero)
                CloseHandle(handle);
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(failure);
            return false;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                ReleaseExportResources(handle, texture);
                return false;
            }

            if (_hasPendingHardware)
            {
                IntPtr oldHandle = _pendingHandle;
                IntPtr oldTexture = _pendingTexture;
                _pendingHandle = IntPtr.Zero;
                _pendingTexture = IntPtr.Zero;
                _hasPendingHardware = false;
                ReleaseExportResources(oldHandle, oldTexture);
                Interlocked.Increment(ref _pendingDroppedFrames);
            }

            _pendingHandle = handle;
            _pendingTexture = texture;
            _pendingWidth = width;
            _pendingHeight = height;
            _hasPendingHardware = true;
        }

        Interlocked.Increment(ref _hardwareExported);
        return true;
    }

    private D3D11Nv12ToRgbaConverter? GetOrCreateConverter()
    {
        if (_converter is not null)
            return _converter;
        if (_converterUnavailable)
            return null;

        IGpuDeviceContext? context = _gpuContext;
        if (context is null
            || context.ApiType != GPUApiType.D3D11
            || context.DeviceHandle == IntPtr.Zero
            || context.ContextHandle == IntPtr.Zero)
        {
            _converterUnavailable = true;
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new InvalidOperationException(
                "未提供就绪的 D3D11 共享设备上下文（IGpuDeviceContext），无法执行 GPU-only 转换。"));
            return null;
        }

        try
        {
            _converter = new D3D11Nv12ToRgbaConverter(context.DeviceHandle, context.ContextHandle);
            return _converter;
        }
        catch (Exception ex)
        {
            _converterUnavailable = true;
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(ex);
            return null;
        }
    }

    /// <summary>UI/渲染线程：取出待处理硬解句柄，导入到 AwAUI 并发布到 GpuSurface。</summary>
    private void TickHardwarePending()
    {
        bool hasPending;
        IntPtr handle = IntPtr.Zero;
        IntPtr texture = IntPtr.Zero;
        int width = 0;
        int height = 0;

        lock (_gate)
        {
            hasPending = _hasPendingHardware;
            if (hasPending)
            {
                handle = _pendingHandle;
                texture = _pendingTexture;
                width = _pendingWidth;
                height = _pendingHeight;
                _pendingHandle = IntPtr.Zero;
                _pendingTexture = IntPtr.Zero;
                _hasPendingHardware = false;
            }
        }

        if (!hasPending)
            return;

        GpuInteropFeature? interop = _interop;
        if (interop is null)
        {
            ReleaseExportResources(handle, texture);
            Interlocked.Increment(ref _importFailures);
            return;
        }

        ImportedGpuTexture? imported;
        try
        {
            var desc = new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.DxgiNtHandle,
                Handle = handle,
                Width = width,
                Height = height,
                Format = ExternalGpuPixelFormat.Bgra8Unorm,
                TopLeftOrigin = true,
                IsPremultiplied = true,
                // 导入成功后由 AwAUI 的导入纹理负责关闭 NT 句柄；导入失败时句柄仍归本类关闭。
                OwnsHandle = true,
            };
            imported = interop.ImportTexture(desc);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(ex);
            ReleaseExportResources(handle, texture);
            return;
        }

        // AwAUI 已持有打开后的纹理与 NT 句柄所有权；释放本类在转换器里保留的原始纹理引用。
        if (texture != IntPtr.Zero)
            Marshal.Release(texture);

        if (!_firstImportLogged)
        {
            _firstImportLogged = true;
            _logger.LogInformation(
                "首个硬解导入纹理：size={Width}x{Height} format={Format} topLeft={TopLeft} valid={Valid}",
                imported.Size.Width, imported.Size.Height, imported.Format, imported.TopLeftOrigin, imported.IsValid);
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

    private static void ReleaseExportResources(IntPtr handle, IntPtr texture)
    {
        if (texture != IntPtr.Zero)
            Marshal.Release(texture);
        if (handle != IntPtr.Zero)
            CloseHandle(handle);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
