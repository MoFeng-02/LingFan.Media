using System;
using Vector3 = System.Numerics.Vector3;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace LingFan.Media.UI.Avalonia;

// SkiaGpuVideoRenderer 的渲染回调与呈现查询段（Render/TryGetLatestPresentation/InitializeAsync/DisposeAsync），部分类，由 SkiaGpuVideoRenderer.cs 按职责拆分，编译期等价。
internal sealed partial class SkiaGpuVideoRenderer
{
    /// <summary>将缓存的表面快照绘制到 Avalonia DrawingContext（Avalonia 渲染线程调用）。</summary>
    /// <remarks>
    /// 合成器每帧重放已记录的 DrawOp——<b>不要</b>在此快照描述符进 op（快照会被重放旧帧）；
    /// op 内部每帧经 <see cref="TryGetLatestPresentation"/> 取最新待呈现帧。
    /// </remarks>
    public void Render(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        if (_disposed)
            return;

        // Android：上屏由 CompositionCustomVisual 的帧循环驱动（见 AttachCompositionCustomVisual），
        // scene 重建路径不再挂 DrawOp（避免双通道重复绘制）。
        if (_compositionVisual is not null)
            return;

        // 渲染回调心跳（Trace 级，每 300 次 约等于 10s@30fps）：统计本方法（scene 重建路径）
        // 的调度频率。Trace 级理由同交付心跳——Information 日志经双 provider 写 logcat，
        // 单次可达数十 ms，不应周期性落在 UI/渲染线程。
        _renderCallbacks++;
        if ((_renderCallbacks % 300) == 1)
            _logger.LogTrace("[SKIA-GPU] 渲染回调 #{N}（渲染线程活跃）", _renderCallbacks);

        var op = new SkiaGpuVideoDrawOp(this)
        {
            Bounds = new Rect(0, 0, _controlSize.X, _controlSize.Y),
        };
        drawingContext.Custom(op);
    }

    /// <summary>
    /// 取当前待呈现快照（锁内）：描述符 + 能力匹配的宿主呈现适配器 + 控件尺寸。
    /// 由 DrawOp 在合成重放时调用（渲染线程）；无待呈现帧返回 <see langword="false"/>。
    /// </summary>
    internal bool TryGetLatestPresentation(
        out SharedGpuSurfaceDescriptor descriptor,
        [NotNullWhen(true)] out IHostSurfacePresenter? presenter,
        out double controlW,
        out double controlH,
        out Stretch stretch)
    {
        descriptor = default;
        presenter = null;
        controlW = _controlSize.X;
        controlH = _controlSize.Y;
        stretch = _stretch;

        lock (_gate)
        {
            if (!_hasPending)
                return false;
            descriptor = _pending;
        }

        // 能力自报选择宿主呈现适配器（DI 注册顺序第一个匹配者，骨架无句柄类型硬编码）。
        foreach (var candidate in _hostPresenters)
        {
            if (candidate.CanPresent(descriptor))
            {
                presenter = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>是否有待呈现帧（合成 Custom Visual 的帧循环查询）。</summary>
    public bool HasPendingFrame
    {
        get
        {
            lock (_gate)
                return _hasPending && !_disposed;
        }
    }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>同步快速释放：共享表面源 Dispose 内含 DeviceWaitIdle，无 I/O 可 await，非伪异步。</remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
