using AwAUI.Graphics.Interop;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// 硬解 AHB 路径：MediaCodec 桥接产出 RGBA AHardwareBuffer；管线线程只校验并保留引用，
// UI 线程经 AwAUI GLES 的 HardwareBuffer 导入后发布。桥接交付前已完成 GPU 写入。
public sealed partial class AwAuiAndroidVideoRenderer
{
    private readonly record struct RetainedImport(
        ImportedGpuTexture Texture,
        AndroidHardwareBufferFrameResource? Owner);

    /// <summary>
    /// 表面恢复/内存压力会让 AwAUI 递增设备代次并清空缓存；此时已导入纹理失效，须从
    /// <see cref="GpuSurface"/> 撤下并排入退场队列，下一帧重新导入。
    /// </summary>
    private void RetireInvalidHardware()
    {
        lock (_gate)
        {
            if (_currentHardware is not { IsValid: false } invalid)
                return;

            _currentHardware = null;
            AndroidHardwareBufferFrameResource? owner = _currentHardwareOwner;
            _currentHardwareOwner = null;
            _surface.Clear();
            _retiredImports.Enqueue(new RetainedImport(invalid, owner));
        }
    }

    private bool PresentHardware(AndroidHardwareBufferFrameResource ahb)
    {
        Interlocked.Increment(ref _hardwareFramesSeen);
        if (ahb.AhbHandle == IntPtr.Zero || ahb.Width <= 0 || ahb.Height <= 0
            || ahb.Format != MediaPixelFormat.RGBA32)
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new NotSupportedException(
                $"Android 硬件帧只支持有效 RGBA32 AHardwareBuffer，收到 {ahb.Format}（{ahb.Width}x{ahb.Height}）。"));
            return false;
        }

        if (!ahb.TryRetain())
        {
            Interlocked.Increment(ref _hardwareExportFailures);
            LogHardwareExportFailure(new ObjectDisposedException(nameof(AndroidHardwareBufferFrameResource)));
            return false;
        }

        bool replacedPending = false;
        lock (_gate)
        {
            if (_disposed)
            {
                ahb.Release();
                Interlocked.Increment(ref _droppedFrames);
                return false;
            }

            if (_pendingHardware is { } old)
            {
                _pendingHardware = null;
                old.Release();
                replacedPending = true;
            }

            _pendingHardware = ahb;
        }

        if (replacedPending)
            Interlocked.Increment(ref _pendingDroppedFrames);
        Interlocked.Increment(ref _hardwareExported);
        return true;
    }

    /// <summary>UI/渲染线程：取出待处理 AHB，导入 AwAUI 并发布到 GpuSurface。</summary>
    private void TickHardwarePending()
    {
        AndroidHardwareBufferFrameResource? pending;
        lock (_gate)
        {
            pending = _pendingHardware;
            _pendingHardware = null;
        }

        if (pending is null)
            return;

        GpuInteropFeature? interop = _interop;
        if (interop is null || !interop.IsAvailable)
        {
            pending.Release();
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(new InvalidOperationException(
                "AwAUI Android GPU 互操作未就绪或不可用；硬件 AHB 帧无法导入。"));
            return;
        }

        ImportedGpuTexture? imported;
        try
        {
            imported = interop.ImportTexture(new ExternalGpuTextureDesc
            {
                HandleKind = ExternalGpuHandleKind.HardwareBuffer,
                Handle = pending.AhbHandle,
                Width = pending.Width,
                Height = pending.Height,
                Format = ExternalGpuPixelFormat.Rgba8Unorm,
                // MediaCodec 桥接按「AHB 行 0 = 图像顶」写入，与 TopLeftOrigin 的语义一致。
                TopLeftOrigin = true,
                IsPremultiplied = true,
            });
        }
        catch (Exception ex)
        {
            pending.Release();
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(ex);
            return;
        }

        if (!_firstImportLogged)
        {
            _firstImportLogged = true;
            _logger.LogInformation(
                "首个 Android 硬解导入纹理：size={Width}x{Height} format={Format} topLeft={TopLeft} valid={Valid}",
                imported.Size.Width, imported.Size.Height, imported.Format, imported.TopLeftOrigin, imported.IsValid);
        }

        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    imported.Dispose();
                    pending.Release();
                    return;
                }

                ImportedGpuTexture? old = _currentHardware;
                AndroidHardwareBufferFrameResource? oldOwner = _currentHardwareOwner;
                _surface.Present(imported, s_hardwareSync);
                _currentHardware = imported;
                _currentHardwareOwner = pending;
                if (old is not null)
                    _retiredImports.Enqueue(new RetainedImport(old, oldOwner));
            }

            Interlocked.Increment(ref _gpuImportedPresented);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(ex);
            DisposeImportedQuietly(imported);
            pending.Release();
        }
    }
}
