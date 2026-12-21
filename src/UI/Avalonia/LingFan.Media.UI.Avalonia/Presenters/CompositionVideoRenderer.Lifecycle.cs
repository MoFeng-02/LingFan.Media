using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

// CompositionVideoRenderer 的生命周期段（DetachCore/Dispose/DisposeAsync/句柄映射），部分类，由 CompositionVideoRenderer.cs 按职责拆分，编译期等价。
internal sealed partial class CompositionVideoRenderer
{
    private void DetachCore()
    {
        if (_attachedVisual is Control control)
            control.SizeChanged -= OnControlSizeChanged;

        _stretchSubscription?.Dispose();
        _stretchSubscription = null;

        // 移除子视觉挂载
        if (_attachedVisual is not null)
            ElementComposition.SetElementChildVisual(_attachedVisual, null!);
        _attachedVisual = null;

        _drawingSurface?.Dispose();
        _drawingSurface = null;

        // CompositionVisual 无公开 Dispose：解除子视觉挂载后由合成器自行回收。
        _surfaceVisual = null;

        // 合成器资源释放本身是「排入合成批次队列」的操作，与之前提交的
        // UpdateWithKeyedMutexAsync / UpdateWithSemaphoresAsync 在同一队列上串行，故无需阻塞等待其完成。
        // 需要确定性等待（例如宿主退出前）请改用 DisposeAsync。
        var imported = _imported;
        _imported = null;
        if (imported is not null)
            _ = imported.DisposeAsync();

        // 信号量（Semaphores 模型）与源同生命周期，随源一并释放导入实例。
        var waitSem = _waitSem;
        _waitSem = null;
        if (waitSem is not null)
            _ = waitSem.DisposeAsync();
        var signalSem = _signalSem;
        _signalSem = null;
        if (signalSem is not null)
            _ = signalSem.DisposeAsync();

        _lastPresent = null;
        _source?.Dispose();
        _source = null;
        _interop = null;
        _handleType = null;
        _lastVersion = 0;
        StopDiagTimer();
    }

    /// <inheritdoc/>
    /// <remarks>同步释放：不阻塞等待挂起的合成提交（禁止 <c>.GetAwaiter().GetResult()</c>）。
    /// 需要「最后一帧提交完成后再拆除」的确定性语义时用 <see cref="DisposeAsync"/>。</remarks>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        DetachCore();
    }

    /// <inheritdoc/>
    /// <remarks>真异步释放：先 await 最后一次合成提交与导入图像释放，再拆除子视觉与共享表面源，
    /// 避免宿主退出时释放仍被合成线程引用的跨设备资源。</remarks>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        Task? pending = _lastPresent;
        _lastPresent = null;
        if (pending is not null)
        {
            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "CompositionVideoRenderer 释放时末帧提交异常（忽略）。");
            }
        }

        ICompositionImportedGpuImage? imported = _imported;
        _imported = null;
        if (imported is not null)
        {
            try
            {
                await imported.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogTrace(ex, "CompositionVideoRenderer 释放导入图像异常（忽略）。");
            }
        }

        DetachCore();
    }

    /// <summary>订阅 VideoView.Stretch 变化的简单 IObserver 实现（避免引入 System.Reactive）。</summary>
    private sealed class StretchObserver : IObserver<Stretch>
    {
        private readonly CompositionVideoRenderer _owner;
        public StretchObserver(CompositionVideoRenderer owner) => _owner = owner;
        public void OnNext(Stretch value) => _owner.OnStretchChanged();
        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }

    /// <summary>
    /// 中立 <see cref="SharedGpuHandleKind"/> -> Avalonia <see cref="KnownPlatformGraphicsExternalImageHandleTypes"/> 的一次映射。
    /// </summary>
    // Android AHB 句柄类型：Avalonia 的 KnownPlatformGraphicsExternalImageHandleTypes 无 AndroidHardwareBuffer 成员，
    // 故 Android AHB 句柄类型字符串需运行时确认。下方候选循环会在合成器实际支持列表中自动认领
    // 含 "HardwareBuffer"/"android" 的入口（不靠硬编码猜测）；Attach 处的诊断日志会打印真实列表供核对。
    private const string AndroidHardwareBufferHandleType = "androidHardwareBuffer";

    private static string? MapHandleKind(SharedGpuHandleKind kind) => kind switch
    {
        SharedGpuHandleKind.D3D11TextureGlobalSharedHandle => KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle,
        SharedGpuHandleKind.D3D11TextureNtHandle => KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle,
        SharedGpuHandleKind.VulkanOpaqueNtHandle => KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaqueNtHandle,
        SharedGpuHandleKind.VulkanOpaquePosixFileDescriptor => KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaquePosixFileDescriptor,
        SharedGpuHandleKind.IOSurfaceRef => KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef,
        SharedGpuHandleKind.AndroidHardwareBuffer => AndroidHardwareBufferHandleType,
        _ => null,
    };

    /// <summary>
    /// 中立 <see cref="SharedGpuSemaphoreKind"/> -> Avalonia
    /// <see cref="KnownPlatformGraphicsExternalSemaphoreHandleTypes"/> 的一次映射。
    /// </summary>
    private static string MapSemaphoreKind(SharedGpuSemaphoreKind kind) => kind switch
    {
        SharedGpuSemaphoreKind.VulkanOpaqueNtHandle => KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaqueNtHandle,
        SharedGpuSemaphoreKind.VulkanOpaquePosixFileDescriptor => KnownPlatformGraphicsExternalSemaphoreHandleTypes.VulkanOpaquePosixFileDescriptor,
        SharedGpuSemaphoreKind.MetalSharedEvent => KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent,
        _ => throw new NotSupportedException($"不支持的共享 GPU 信号量句柄类型：{kind}。"),
    };
}
