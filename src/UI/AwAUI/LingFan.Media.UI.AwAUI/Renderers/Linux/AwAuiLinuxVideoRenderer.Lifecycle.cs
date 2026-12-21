using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Vulkan;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// 渲染器的 IVideoRenderer 生命周期段：Attach/Detach、Present 入口、Clear 与同步/异步释放。
public sealed partial class AwAuiLinuxVideoRenderer
{
    /// <inheritdoc/>
    public void Attach(IRenderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _attached = true;
    }

    /// <inheritdoc/>
    public void Detach()
    {
        _attached = false;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 未附加到视图或已释放时丢弃帧并累计 <see cref="DroppedFrames"/>。
    /// 硬解帧经共享表面写入并保留待导入 FD；纹理导入与发布在 UI 线程的 <see cref="OnRenderTick"/> 完成。
    /// </remarks>
    public void Present(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!_attached || _disposed)
        {
            Interlocked.Increment(ref _droppedFrames);
            return;
        }

        _ = TryPresent(frame);
    }

    /// <inheritdoc/>
    /// <remarks>清空当前画面：等待 GPU 工作完成后回收待处理 FD、已发布纹理与保留位图。</remarks>
    public void Clear()
    {
        List<ImportedGpuTexture> imported = new();
        List<Bitmap> bitmaps = new();
        nint device;

        lock (_gate)
        {
            if (_disposed)
                return;

            _pendingHardware = null;
            if (_currentHardware is { } current)
            {
                _currentHardware = null;
                imported.Add(current);
            }
            foreach (ImportedGpuTexture cached in _hardwareTextures.Values)
            {
                if (!imported.Contains(cached))
                    imported.Add(cached);
            }
            _hardwareTextures.Clear();
            _hardwareVersion = 0;
            while (_retiredImports.TryDequeue(out ImportedGpuTexture? retired))
                imported.Add(retired);
            if (_latestBitmap is { } latest)
            {
                bitmaps.Add(latest);
                _latestBitmap = null;
            }
            while (_retiredBitmaps.Count > 0)
                bitmaps.Add(_retiredBitmaps.Dequeue());
            _lastPublishedSoftware = false;
            device = _deviceHandle;
            try
            {
                _surface.Clear();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空 AwAUI Linux 视频表面失败。");
            }
            _produceGate.Set();
        }

        WaitDeviceIdle(device);
        foreach (ImportedGpuTexture texture in imported)
            DisposeImportedQuietly(texture);
        foreach (Bitmap bitmap in bitmaps)
            bitmap.Dispose();
    }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        List<ImportedGpuTexture> imported = new();
        List<Bitmap> bitmaps = new();
        ISharedGpuSurfaceSource? source;
        nint device;

        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _attached = false;
            _pendingHardware = null;
            if (_currentHardware is { } current)
            {
                _currentHardware = null;
                imported.Add(current);
            }
            foreach (ImportedGpuTexture cached in _hardwareTextures.Values)
            {
                if (!imported.Contains(cached))
                    imported.Add(cached);
            }
            _hardwareTextures.Clear();
            _hardwareVersion = 0;
            while (_retiredImports.TryDequeue(out ImportedGpuTexture? retired))
                imported.Add(retired);
            if (_latestBitmap is { } latest)
            {
                bitmaps.Add(latest);
                _latestBitmap = null;
            }
            while (_retiredBitmaps.Count > 0)
                bitmaps.Add(_retiredBitmaps.Dequeue());

            source = _source;
            _source = null;
            _interop = null;
            device = _deviceHandle;
            _deviceHandle = 0;
            _produceGate.Set();
        }

        _surface.Dispose();
        WaitDeviceIdle(device);
        foreach (ImportedGpuTexture texture in imported)
            DisposeImportedQuietly(texture);
        source?.Dispose();
        foreach (Bitmap bitmap in bitmaps)
            bitmap.Dispose();
    }

    private void WaitDeviceIdle(nint device)
    {
        if (device == 0)
            return;
        try
        {
            _ = VulkanNative.WaitDeviceIdle(device);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "等待 AwAUI Vulkan 设备空闲失败（继续释放资源）。");
        }
    }

    private void DisposeImportedQuietly(ImportedGpuTexture texture)
    {
        try
        {
            texture.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "释放 AwAUI Linux 导入纹理失败。");
        }
    }
}
