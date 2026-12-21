using System.Collections.Concurrent;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using LingFan.Media.Renderers.Metal;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// macOS / iOS 上的 AwAUI 视频渲染器：硬件帧经 Metal 渲染成 BGRA8 IOSurface，交给 AwAUI
/// <see cref="GpuInteropFeature.ImportTexture"/> 导入并发布；软件帧以及无法导入的硬件帧走 CPU 位图回退。
/// </summary>
/// <remarks>
/// <para><b>线程模型</b>：<see cref="Present"/> 在播放管线线程完成 GPU 转换与 IOSurface 导出，把独立
/// IOSurface 句柄放进单槽待处理位；<see cref="OnRenderTick"/> 在 AwAUI UI/渲染线程导入、发布与回收退场纹理。
/// 宿主通常经 <see cref="VideoView"/> 使用本渲染器。</para>
/// <para><b>零拷贝边界</b>：硬件帧在 GPU 内由 Metal 着色器把解码纹理绘制到 BGRA8 IOSurface，不调用
/// <see cref="IGpuTextureResource.ReadbackToCpu"/>；<see cref="CpuReadbackFrames"/> 在正常硬件路径为 0。</para>
/// <para><b>所有权</b>：不接管 <see cref="VideoFrame"/>；<see cref="Dispose"/> 须在播放停止后于 UI 线程调用。
/// 依赖宿主先通过 <c>AddMetalRenderer()</c> 注册共享 <see cref="IGpuDeviceContext"/> 与零拷贝帧生产者。</para>
/// </remarks>
public sealed partial class AwAuiAppleVideoRenderer : IAwAuiVideoRenderer, IAwAuiVideoStats
{
    private static readonly TimeSpan s_presentationLatency = TimeSpan.FromMilliseconds(16);
    private static readonly ExternalGpuFrameSync s_hardwareSync = new()
    {
        Kind = ExternalGpuSyncKind.None,
    };

    private readonly GpuSurface _surface = new();
    private readonly IGpuDeviceContext? _gpuContext;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _interopReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<Bitmap> _retiredBitmaps = new();
    private readonly ConcurrentQueue<ImportedGpuTexture> _retiredImported = new();

    private volatile GpuInteropFeature? _interop;
    private volatile bool _disposed;
    private volatile bool _attached;

    // 管线线程 → UI 线程的单槽待上屏 IOSurface（+1 CF 引用），由 _gate 保护。
    private bool _hasPendingHardware;
    private nint _pendingSurface;
    private int _pendingWidth;
    private int _pendingHeight;

    // 仅 UI 线程读写：当前发布在 GpuSurface 上的硬件导入纹理。
    private ImportedGpuTexture? _currentHardware;

    // 已发布到 GpuSurface 的最新位图（_gate 保护）。被新帧替换后进入 _retiredBitmaps，
    // 只在 UI 线程的帧节拍开始处释放，此时上一帧渲染（含并行分带）已经结束。
    private Bitmap? _latestBitmap;

    // 仅管线线程使用：Metal 帧 → BGRA8 IOSurface 离屏渲染器（惰性创建）。
    private MetalBgraSurfaceExporter? _exporter;
    private bool _exporterUnavailable;

    private long _hardwareFramesSeen;
    private long _softwareFramesSeen;
    private long _hardwareExported;
    private long _gpuImportedPresented;
    private long _bitmapPresented;
    private long _cpuReadbackFrames;
    private long _skippedFrames;
    private long _droppedFrames;
    private long _importFailures;
    private long _hardwareExportFailures;
    private long _pendingDroppedFrames;
    private long _bitmapDecodeFailures;
    private long _contextLostCount;

    private bool _hardwareExportFailureLogged;
    private bool _importFailureLogged;
    private bool _bitmapDecodeFailureLogged;

    /// <summary>
    /// 初始化 <see cref="AwAuiAppleVideoRenderer"/> 的新实例。
    /// </summary>
    /// <param name="gpuContext">Metal 共享设备上下文（可由 Metal 渲染器注册提供；可为 null）。</param>
    /// <param name="logger">日志。</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> 为 null。</exception>
    public AwAuiAppleVideoRenderer(IGpuDeviceContext? gpuContext, ILogger logger)
    {
        _gpuContext = gpuContext;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public GpuSurface Surface => _surface;

    /// <inheritdoc/>
    public bool IsGpuInteropActive => _interop is { IsAvailable: true };

    /// <inheritdoc/>
    public TimeSpan PresentationLatency => s_presentationLatency;

    /// <inheritdoc/>
    public long HardwareFramesSeen => Interlocked.Read(ref _hardwareFramesSeen);

    /// <inheritdoc/>
    public long SoftwareFramesSeen => Interlocked.Read(ref _softwareFramesSeen);

    /// <summary>Metal 成功渲染成 BGRA8 IOSurface 的硬件帧数。</summary>
    public long HardwareExported => Interlocked.Read(ref _hardwareExported);

    /// <inheritdoc/>
    public long GpuImportedPresented => Interlocked.Read(ref _gpuImportedPresented);

    /// <inheritdoc/>
    public long BitmapPresented => Interlocked.Read(ref _bitmapPresented);

    /// <inheritdoc/>
    public long CpuReadbackFrames => Interlocked.Read(ref _cpuReadbackFrames);

    /// <inheritdoc/>
    public long SkippedFrames => Interlocked.Read(ref _skippedFrames);

    /// <inheritdoc/>
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    /// <inheritdoc/>
    public long ImportFailures => Interlocked.Read(ref _importFailures);

    /// <inheritdoc/>
    public long BitmapDecodeFailures => Interlocked.Read(ref _bitmapDecodeFailures);

    /// <inheritdoc/>
    public long HardwareExportFailures => Interlocked.Read(ref _hardwareExportFailures);

    /// <inheritdoc/>
    public long PendingDroppedFrames => Interlocked.Read(ref _pendingDroppedFrames);

    /// <inheritdoc/>
    public long ContextLostCount => Interlocked.Read(ref _contextLostCount);

    /// <summary>
    /// 等待 AwAUI 报告一次 GPU 互操作状态（含不可用结论）。
    /// </summary>
    /// <param name="timeout">等待上限。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>互操作可用返回 <see langword="true"/>；不可用或超时返回 <see langword="false"/>。</returns>
    public async Task<bool> WaitForInteropAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        try
        {
            return await _interopReady.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public void OnInteropReady(GpuViewportReadyEventArgs args)
    {
        ArgumentNullException.ThrowIfNull(args);

        bool usable = false;
        if (args.Interop is { } interop)
        {
            try
            {
                usable = interop.IsAvailable
                    && interop.SupportedHandleKinds.Contains(ExternalGpuHandleKind.IOSurface);
                if (usable)
                {
                    _interop = interop;
                    _logger.LogInformation(
                        "AwAUI GPU 互操作就绪：backend={Backend} handles=[{Handles}] sync=[{Sync}]。",
                        interop.BackendApi,
                        string.Join(",", interop.SupportedHandleKinds),
                        string.Join(",", interop.SupportedSyncKinds));
                }
                else
                {
                    _logger.LogWarning(
                        "AwAUI GPU 互操作能力不足（可用={Available}，句柄=[{Handles}]），视频走软件位图回退。",
                        interop.IsAvailable,
                        string.Join(",", interop.SupportedHandleKinds));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "查询 AwAUI GPU 互操作能力失败，视频走软件位图回退。");
            }
        }
        else
        {
            _logger.LogInformation("AwAUI 运行在软件渲染后端（Interop == null），视频走软件位图回退。");
        }

        _interopReady.TrySetResult(usable);
    }

    /// <inheritdoc/>
    public void OnRenderTick(GpuViewportFrameEventArgs args)
    {
        if (_disposed)
            return;
        DrainRetiredBitmaps();
        DrainRetiredImported();
        TickHardwarePending();
    }

    /// <inheritdoc/>
    public void OnContextLost()
    {
        Interlocked.Increment(ref _contextLostCount);
        _interop = null;
        _logger.LogWarning("AwAUI GPU 互操作报告上下文丢失，后续硬件帧回退为 CPU 回读位图。");
    }

    private bool TryPresent(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (_disposed)
        {
            Interlocked.Increment(ref _droppedFrames);
            return false;
        }

        if (frame.Resource is IGpuTextureResource gpu)
            return PresentGpuFrame(frame, gpu);
        if (frame.Resource is SoftwareFrameResource software)
            return PresentSoftwareFrame(frame, software);

        Interlocked.Increment(ref _skippedFrames);
        return false;
    }

    private void DrainRetiredImported()
    {
        while (_retiredImported.TryDequeue(out ImportedGpuTexture? texture))
            DisposeImportedQuietly(texture);
    }

    private void DisposeImportedQuietly(ImportedGpuTexture texture)
    {
        try
        {
            texture.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "释放 AwAUI 导入纹理失败。");
        }
    }

    private void LogHardwareExportFailure(Exception? failure)
    {
        if (_hardwareExportFailureLogged)
            return;
        _hardwareExportFailureLogged = true;
        _logger.LogWarning(failure, "硬件帧 Metal IOSurface 导出失败，本帧及后续失败帧回落 CPU 回读。");
    }

    private void LogImportFailure(Exception ex)
    {
        if (_importFailureLogged)
            return;
        _importFailureLogged = true;
        _logger.LogWarning(ex, "AwAUI ImportTexture 失败，本帧丢弃。");
    }

    private void LogBitmapDecodeFailure(string reason, Exception? exception = null)
    {
        if (_bitmapDecodeFailureLogged)
            return;
        _bitmapDecodeFailureLogged = true;
        if (exception is null)
            _logger.LogWarning("软件帧转位图失败，后续同类帧只计数不刷日志：{Reason}", reason);
        else
            _logger.LogWarning(exception, "软件帧转位图失败，后续同类帧只计数不刷日志：{Reason}", reason);
    }

    private static void ReleaseSurface(nint surface)
    {
        if (surface != nint.Zero)
            AppleRuntime.CFRelease(surface);
    }
}
