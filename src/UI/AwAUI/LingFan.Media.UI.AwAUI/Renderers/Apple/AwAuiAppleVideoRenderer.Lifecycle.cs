using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// 渲染器的 IVideoRenderer 生命周期段：Attach/Detach、Present 入口、Clear 与同步/异步释放。
public sealed partial class AwAuiAppleVideoRenderer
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
    /// 硬件帧在本方法返回前完成 Metal 到 BGRA8 IOSurface 的渲染并等待命令完成；
    /// 纹理导入与发布在 UI 线程的 <see cref="OnRenderTick"/> 完成。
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
    /// <remarks>清空当前画面：回收待处理 IOSurface、已发布纹理与保留位图，并断开 <see cref="Surface"/> 的当前帧。</remarks>
    public void Clear()
    {
        List<ImportedGpuTexture> imported = new();
        List<Bitmap> bitmaps = new();
        bool hasPending;
        nint pendingSurface = nint.Zero;

        lock (_gate)
        {
            if (_disposed)
                return;

            hasPending = _hasPendingHardware;
            if (hasPending)
            {
                _hasPendingHardware = false;
                pendingSurface = _pendingSurface;
                _pendingSurface = nint.Zero;
            }

            if (_currentHardware is { } current)
            {
                imported.Add(current);
                _currentHardware = null;
            }
            while (_retiredImported.TryDequeue(out ImportedGpuTexture? texture))
                imported.Add(texture);
            if (_latestBitmap is { } latest)
            {
                bitmaps.Add(latest);
                _latestBitmap = null;
            }
            while (_retiredBitmaps.Count > 0)
                bitmaps.Add(_retiredBitmaps.Dequeue());

            try
            {
                _surface.Clear();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "清空 AwAUI 视频表面失败。");
            }
        }

        if (hasPending)
            ReleaseSurface(pendingSurface);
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
        bool hasPending;
        nint pendingSurface = nint.Zero;

        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _attached = false;

            hasPending = _hasPendingHardware;
            if (hasPending)
            {
                _hasPendingHardware = false;
                pendingSurface = _pendingSurface;
                _pendingSurface = nint.Zero;
            }

            if (_currentHardware is { } current)
            {
                imported.Add(current);
                _currentHardware = null;
            }
            if (_latestBitmap is { } latest)
            {
                bitmaps.Add(latest);
                _latestBitmap = null;
            }
            while (_retiredBitmaps.Count > 0)
                bitmaps.Add(_retiredBitmaps.Dequeue());
        }

        _surface.Dispose();
        while (_retiredImported.TryDequeue(out ImportedGpuTexture? texture))
            imported.Add(texture);
        if (hasPending)
            ReleaseSurface(pendingSurface);

        foreach (ImportedGpuTexture texture in imported)
            DisposeImportedQuietly(texture);
        foreach (Bitmap bitmap in bitmaps)
            bitmap.Dispose();

        _exporter?.Dispose();
        _exporter = null;
        _interop = null;
    }
}
