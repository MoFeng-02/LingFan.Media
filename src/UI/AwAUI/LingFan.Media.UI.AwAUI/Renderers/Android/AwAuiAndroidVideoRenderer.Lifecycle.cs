using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using LingFan.Media.GPUShare.Android;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// 渲染器的 IVideoRenderer 生命周期段：Attach/Detach、Present 入口、Clear 与同步/异步释放。
public sealed partial class AwAuiAndroidVideoRenderer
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
    /// 硬解帧只保留 AHB 引用放入待处理槽；纹理导入与发布在 UI 线程的 <see cref="OnRenderTick"/> 完成。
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
    /// <remarks>清空当前画面：回收待处理 AHB、已发布纹理与保留位图，并断开 <see cref="Surface"/> 的当前帧。</remarks>
    public void Clear()
    {
        List<ImportedGpuTexture> imported = new();
        List<AndroidHardwareBufferFrameResource> owners = new();
        List<Bitmap> bitmaps = new();

        lock (_gate)
        {
            if (_disposed)
                return;

            CollectOwnedResources(imported, owners, bitmaps);
            try
            {
                _surface.Clear();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空 AwAUI 视频表面失败。");
            }
        }

        ReleaseCollectedResources(imported, owners, bitmaps);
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
        List<AndroidHardwareBufferFrameResource> owners = new();
        List<Bitmap> bitmaps = new();

        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _attached = false;
            CollectOwnedResources(imported, owners, bitmaps);
        }

        _surface.Dispose();
        ReleaseCollectedResources(imported, owners, bitmaps);
        _interop = null;
    }

    /// <summary>在持有 <see cref="_gate"/> 时收集当前持有的纹理、AHB 引用与位图。</summary>
    private void CollectOwnedResources(
        List<ImportedGpuTexture> imported,
        List<AndroidHardwareBufferFrameResource> owners,
        List<Bitmap> bitmaps)
    {
        if (_pendingHardware is { } pending)
        {
            _pendingHardware = null;
            owners.Add(pending);
        }

        if (_currentHardware is { } current)
        {
            imported.Add(current);
            _currentHardware = null;
            if (_currentHardwareOwner is { } currentOwner)
            {
                owners.Add(currentOwner);
                _currentHardwareOwner = null;
            }
        }

        while (_retiredImports.TryDequeue(out RetainedImport retired))
        {
            imported.Add(retired.Texture);
            if (retired.Owner is { } owner)
                owners.Add(owner);
        }

        if (_latestBitmap is { } latest)
        {
            bitmaps.Add(latest);
            _latestBitmap = null;
        }
        while (_retiredBitmaps.Count > 0)
            bitmaps.Add(_retiredBitmaps.Dequeue());
    }

    private void ReleaseCollectedResources(
        List<ImportedGpuTexture> imported,
        List<AndroidHardwareBufferFrameResource> owners,
        List<Bitmap> bitmaps)
    {
        // 先销毁 EGLImage/GL 纹理，再归还 AHB 引用；否则导入纹理释放前 AHB 可能已被回收。
        foreach (ImportedGpuTexture texture in imported)
            DisposeImportedQuietly(texture);
        foreach (AndroidHardwareBufferFrameResource owner in owners)
            owner.Release();
        foreach (Bitmap bitmap in bitmaps)
            bitmap.Dispose();
    }
}
