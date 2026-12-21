using AwAUI.Graphics.Interop;
using LingFan.Media.GPUShare.Vulkan;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// Linux 共享表面的 UI 线程导入职责段：按版本与句柄缓存导入纹理，发布最新帧并回收失效纹理。
public sealed partial class AwAuiLinuxVideoRenderer
{

    /// <summary>UI/渲染线程：按版本与句柄缓存导入纹理，发布最新待处理共享表面。</summary>
    private void TickHardwarePending()
    {
        PendingHardware? pending;
        lock (_gate)
        {
            pending = _pendingHardware;
            _pendingHardware = null;
        }
        if (pending is null)
            return;

        GpuInteropFeature? interop = _interop;
        if (interop is null || !interop.IsAvailable || _source is null)
        {
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(new InvalidOperationException("AwAUI Vulkan GPU 互操作未就绪或不可用。"));
            _produceGate.Set();
            return;
        }

        var key = (pending.Version, pending.Handle);
        ImportedGpuTexture? imported = null;
        List<ImportedGpuTexture>? obsolete = null;
        lock (_gate)
        {
            if (_disposed)
            {
                _produceGate.Set();
                return;
            }
            if (_hardwareVersion != pending.Version)
            {
                obsolete = new List<ImportedGpuTexture>(_hardwareTextures.Values);
                _hardwareTextures.Clear();
                if (_currentHardware is { } current && !obsolete.Contains(current))
                    obsolete.Add(current);
                _currentHardware = null;
                _surface.Clear();
                _hardwareVersion = pending.Version;
            }
            if (_hardwareTextures.TryGetValue(key, out ImportedGpuTexture? cached))
            {
                if (cached.IsValid)
                {
                    imported = cached;
                }
                else
                {
                    _hardwareTextures.Remove(key);
                    (obsolete ??= new List<ImportedGpuTexture>()).Add(cached);
                    if (ReferenceEquals(_currentHardware, cached))
                    {
                        _currentHardware = null;
                        _surface.Clear();
                    }
                }
            }
        }

        if (obsolete is { Count: > 0 })
        {
            WaitDeviceIdle(_deviceHandle);
            foreach (ImportedGpuTexture texture in obsolete)
                DisposeImportedQuietly(texture);
        }

        if (imported is null)
        {
            try
            {
                imported = interop.ImportTexture(new ExternalGpuTextureDesc
                {
                    HandleKind = ExternalGpuHandleKind.VulkanOpaqueFd,
                    Handle = pending.Handle,
                    Width = pending.Width,
                    Height = pending.Height,
                    Format = ExternalGpuPixelFormat.Rgba8Unorm,
                    MemoryOffset = (long)pending.MemoryOffset,
                    MemorySize = (long)pending.MemorySize,
                    // 共享表面源按 Linux Opaque FD 消费约定翻转写入行；此处标记左下原点让合成器再翻转 V。
                    TopLeftOrigin = false,
                    IsPremultiplied = true,
                    OwnsHandle = false,
                });
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _importFailures);
                LogImportFailure(ex);
                _produceGate.Set();
                return;
            }

            if (imported is null)
            {
                Interlocked.Increment(ref _importFailures);
                LogImportFailure(new InvalidOperationException("AwAUI ImportTexture 返回了 null。"));
                _produceGate.Set();
                return;
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    imported.Dispose();
                    _produceGate.Set();
                    return;
                }
                _hardwareTextures[key] = imported;
            }
        }

        if (!_firstImportLogged)
        {
            _firstImportLogged = true;
            _logger.LogInformation(
                "首个 Linux 硬解导入纹理：size={Width}x{Height} format={Format} topLeft={TopLeft} valid={Valid} version={Version}",
                imported.Size.Width, imported.Size.Height, imported.Format, imported.TopLeftOrigin, imported.IsValid, pending.Version);
        }

        try
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    imported.Dispose();
                    _produceGate.Set();
                    return;
                }

                _currentHardware = imported;
                if (_lastPublishedSoftware)
                {
                    _surface.Clear();
                    _lastPublishedSoftware = false;
                    // 表面已断开位图帧；当前帧节拍尚未开始渲染，此时释放最新位图不会打断任何读取。
                    Bitmap? stale = _latestBitmap;
                    _latestBitmap = null;
                    stale?.Dispose();
                }
                _surface.Present(imported, s_hardwareSync, () => OnHardwareConsumed(imported));
            }
            Interlocked.Increment(ref _gpuImportedPresented);
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref _importFailures);
            LogImportFailure(ex);
            _produceGate.Set();
        }
    }

    /// <summary>首次采样提交后等待 GPU 完成、释放生产闸门，并把同一纹理替换为无回调快照供后续 UI 重绘。</summary>
    private void OnHardwareConsumed(ImportedGpuTexture texture)
    {
        bool isCurrent;
        lock (_gate)
            isCurrent = ReferenceEquals(_currentHardware, texture);

        WaitDeviceIdle(_deviceHandle);
        _produceGate.Set();
        if (_disposed || !isCurrent)
            return;

        try
        {
            _surface.Present(texture, default);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "替换 Linux 外部纹理的同步快照失败。");
        }
    }

    private void RetireInvalidHardware()
    {
        lock (_gate)
        {
            if (_currentHardware is not { IsValid: false } invalid)
                return;
            _currentHardware = null;
            _surface.Clear();
            _retiredImports.Enqueue(invalid);
        }
    }

    private void DrainRetiredImports()
    {
        while (_retiredImports.TryDequeue(out ImportedGpuTexture? texture))
        {
            try
            {
                texture.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "释放 Linux 导入纹理失败。");
            }
        }
    }
}
