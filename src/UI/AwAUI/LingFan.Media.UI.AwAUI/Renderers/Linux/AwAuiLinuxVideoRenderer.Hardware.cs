using AwAUI.Graphics.Interop;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// Linux 硬件帧路径：管线线程把 VAAPI→Vulkan 图像写入多槽共享表面并保留待导入 FD；
// UI 线程经 AwAUI Vulkan 导入为纹理后发布；生产者在上一帧被 GPU 采样完成后才写入下一槽。
public sealed partial class AwAuiLinuxVideoRenderer
{
    private sealed record PendingHardware(
        nint Handle, int Width, int Height, ulong MemoryOffset, ulong MemorySize, ulong Version);

    /// <inheritdoc/>
    public void OnInteropReady(GpuViewportReadyEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        bool usable = false;
        if (args.Interop is { } interop)
        {
            try
            {
                bool capabilities = interop.IsAvailable
                    && string.Equals(interop.BackendApi, "Vulkan", StringComparison.OrdinalIgnoreCase)
                    && interop.NativeDeviceHandle != 0
                    && interop.DeviceUuid.Length == 16
                    && interop.SupportedHandleKinds.Contains(ExternalGpuHandleKind.VulkanOpaqueFd)
                    && interop.SupportedSyncKinds.Contains(ExternalGpuSyncKind.ImplicitSameQueue)
                    && _surfaceFactory is not null;
                if (capabilities)
                {
                    InitializeHardware(interop);
                    usable = true;
                }
                else
                {
                    _logger.LogWarning(
                        "AwAUI Linux GPU 互操作能力不足（backend={Backend}，可用={Available}，句柄=[{Handles}]，同步=[{Sync}]），硬件帧将无法显示。",
                        interop.BackendApi,
                        interop.IsAvailable,
                        string.Join(",", interop.SupportedHandleKinds),
                        string.Join(",", interop.SupportedSyncKinds));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "初始化 Linux 共享表面互操作失败，硬件帧将无法显示。");
            }
        }
        else
        {
            _logger.LogInformation("AwAUI 运行在软件渲染后端（Interop == null），Linux 硬件帧无法显示，请使用软件解码帧。");
        }

        _interopReady.TrySetResult(usable);
    }

    private void InitializeHardware(GpuInteropFeature interop)
    {
        ISharedGpuSurfaceSourceFactory factory = _surfaceFactory
            ?? throw new InvalidOperationException("Vulkan 共享表面源工厂不可用。");
        var target = new SharedGpuAdapterIdentity(interop.DeviceUuid, default);
        ISharedGpuSurfaceSource source = factory.Create(target);
        try
        {
            if (source.HandleKind != SharedGpuHandleKind.VulkanOpaquePosixFileDescriptor
                || source.SyncMode != SharedGpuSyncMode.None)
            {
                throw new NotSupportedException(
                    $"AwAUI Linux 渲染器需要无外部信号量的 Vulkan Opaque FD 源，收到 {source.HandleKind}/{source.SyncMode}。");
            }

            _deviceHandle = interop.NativeDeviceHandle;
            _interop = interop;
            _source = source;

            _logger.LogInformation(
                "AwAUI Linux GPU 互操作就绪：backend={Backend} uuid={Uuid} handles=[{Handles}] sync=[{Sync}]，共享表面按帧消费与设备空闲交接。",
                interop.BackendApi,
                Convert.ToHexString(interop.DeviceUuid.Span),
                string.Join(",", interop.SupportedHandleKinds),
                string.Join(",", interop.SupportedSyncKinds));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private bool PresentHardware(VideoFrame frame, IGpuTextureResource gpu)
    {
        Interlocked.Increment(ref _hardwareFramesSeen);
        if (gpu.ApiType != GPUApiType.Vulkan)
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new NotSupportedException($"Linux 硬件帧需要 Vulkan GPU 资源，收到 {gpu.ApiType}。"));
            return false;
        }

        ISharedGpuSurfaceSource? source = _source;
        if (source is null || _interop is not { IsAvailable: true })
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new InvalidOperationException("AwAUI Vulkan 共享表面尚未就绪。"));
            return false;
        }

        // 上一帧被 AwAUI 采样并由 GPU 完成后才允许写入下一槽；这是管线线程上的呈现背压。
        _produceGate.Wait();
        if (_disposed || !_attached)
        {
            Interlocked.Increment(ref _droppedFrames);
            return false;
        }

        SharedGpuSurfaceDescriptor descriptor;
        try
        {
            if (!source.TryWriteFrame(frame, out descriptor))
            {
                Interlocked.Increment(ref _hardwareExportFailures);
                LogHardwareExportFailure(new InvalidOperationException("共享表面源跳过了本帧（格式不支持或写入失败）。"));
                _produceGate.Set();
                return false;
            }
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(ex);
            _produceGate.Set();
            return false;
        }

        if (descriptor.Kind != SharedGpuHandleKind.VulkanOpaquePosixFileDescriptor
            || descriptor.Handle == 0
            || descriptor.Width <= 0
            || descriptor.Height <= 0
            || descriptor.Format != SharedGpuSurfaceFormat.R8G8B8A8UNorm)
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new NotSupportedException(
                $"共享表面描述符不受支持：kind={descriptor.Kind} format={descriptor.Format} size={descriptor.Width}x{descriptor.Height}。"));
            _produceGate.Set();
            return false;
        }

        var pending = new PendingHardware(
            descriptor.Handle, descriptor.Width, descriptor.Height, descriptor.MemoryOffset, descriptor.MemorySize, descriptor.Version);
        PendingHardware? replaced;
        lock (_gate)
        {
            if (_disposed)
            {
                Interlocked.Increment(ref _droppedFrames);
                _produceGate.Set();
                return false;
            }
            replaced = _pendingHardware;
            _pendingHardware = pending;
        }

        if (replaced is not null)
            Interlocked.Increment(ref _pendingDroppedFrames);
        Interlocked.Increment(ref _hardwareExported);
        return true;
    }
}
