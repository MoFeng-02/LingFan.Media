using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Apple 无空域合成上屏源：把视频帧经 Metal 渲染到新的 BGRA8 IOSurface，交付
/// <see cref="SharedGpuHandleKind.IOSurfaceRef"/> 供 Avalonia 合成器导入采样。
/// </summary>
/// <remarks>
/// <para>同步模型为 <see cref="SharedGpuSyncMode.Semaphores"/> + 时间线值：每帧导出命令在提交前向
/// <c>MTLSharedEvent</c> 发信，消费方按等待值采样并以同一值回信；每帧使用独立 IOSurface，
/// 不存在对同一表面的覆写竞态。</para>
/// <para>句柄由本源持有，最近若干个 IOSurface 保留到窗口滚过，避免 UI 线程尚未导入时提前释放。</para>
/// </remarks>
internal sealed class MetalSharedSurfaceSource : ISharedGpuSurfaceSource
{
    private const int RetainedSurfaceCount = 6;

    private readonly MetalGpuFrameProducer _producer;
    private readonly MetalBgraSurfaceExporter _exporter;
    private readonly Microsoft.Extensions.Logging.ILogger _logger;
    private readonly nint[] _retainedSurfaces = new nint[RetainedSurfaceCount];
    private readonly nint _waitEvent;
    private readonly nint _signalEvent;
    private int _nextSlot;
    private long _version;
    private long _sequence;
    private long _semaphoreValue;
    private bool _disposed;
    private bool _failureLogged;

    internal MetalSharedSurfaceSource(MetalGpuFrameProducer producer,
        Microsoft.Extensions.Logging.ILogger<MetalSharedSurfaceSource> logger)
    {
        _producer = producer ?? throw new ArgumentNullException(nameof(producer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (!producer.IsImportSupported(GpuFrameImportKind.IOSurface) || producer.DeviceHandle == nint.Zero)
            throw new NotSupportedException("Metal 共享表面源：Metal 设备不可用或 IOSurface 导入未通过预检。");
        nint device = producer.DeviceHandle;
        _waitEvent = AppleRuntime.objc_msgSend(device, AppleRuntime.Sel("newSharedEvent"));
        _signalEvent = AppleRuntime.objc_msgSend(device, AppleRuntime.Sel("newSharedEvent"));
        if (_waitEvent == nint.Zero || _signalEvent == nint.Zero)
        {
            if (_waitEvent != nint.Zero) AppleRuntime.objc_release(_waitEvent);
            if (_signalEvent != nint.Zero) AppleRuntime.objc_release(_signalEvent);
            throw new NotSupportedException("Metal 共享表面源：MTLSharedEvent 创建失败。");
        }
        _exporter = new MetalBgraSurfaceExporter(device, logger);
    }

    /// <inheritdoc/>
    public SharedGpuHandleKind HandleKind => SharedGpuHandleKind.IOSurfaceRef;

    /// <inheritdoc/>
    public SharedGpuSyncMode SyncMode => SharedGpuSyncMode.Semaphores;

    /// <inheritdoc/>
    public ulong ConsumerAcquireKey => 0;

    /// <inheritdoc/>
    public ulong ConsumerReleaseKey => 0;

    /// <inheritdoc/>
    public SharedGpuSemaphorePair? Semaphores
    {
        get
        {
            ulong value = (ulong)Volatile.Read(ref _semaphoreValue);
            return new SharedGpuSemaphorePair(
                _waitEvent, _signalEvent, SharedGpuSemaphoreKind.MetalSharedEvent, value, value);
        }
    }

    /// <inheritdoc/>
    public bool TryWriteFrame(VideoFrame frame, out SharedGpuSurfaceDescriptor descriptor)
    {
        descriptor = default;
        if (_disposed || frame?.Resource is null)
            return false;

        nint surface;
        int width;
        int height;
        Exception? failure;
        bool ok;
        ulong value = (ulong)_semaphoreValue + 1;
        switch (frame.Resource)
        {
            case IGpuTextureResource gpu:
                ok = _exporter.TryExport(gpu, out surface, out width, out height, out failure, _waitEvent, value);
                break;
            case ISoftwareFrameResource sw:
                ok = _exporter.TryExportSoftware(sw, out surface, out width, out height, out failure, _waitEvent, value);
                break;
            default:
                ok = false;
                surface = nint.Zero;
                width = 0;
                height = 0;
                failure = new NotSupportedException(
                    $"Metal 共享表面源不支持帧资源 {frame.Resource.GetType().Name}。");
                break;
        }

        if (!ok || surface == nint.Zero)
        {
            if (surface != nint.Zero)
                AppleRuntime.CFRelease(surface);
            if (!_failureLogged)
            {
                _failureLogged = true;
                _logger.LogWarning(failure, "Metal 共享表面写入失败，本帧跳过；后续失败只计数。");
            }
            return false;
        }

        int slot = _nextSlot;
        _nextSlot = (_nextSlot + 1) % RetainedSurfaceCount;
        nint old = _retainedSurfaces[slot];
        _retainedSurfaces[slot] = surface;
        if (old != nint.Zero)
            AppleRuntime.CFRelease(old);

        _version++;
        _sequence++;
        Volatile.Write(ref _semaphoreValue, (long)value);
        descriptor = new SharedGpuSurfaceDescriptor(
            surface,
            SharedGpuHandleKind.IOSurfaceRef,
            width,
            height,
            SharedGpuSurfaceFormat.B8G8R8A8UNorm,
            (ulong)_version,
            SharedGpuSyncMode.Semaphores,
            RotationDegrees: frame.RotationDegrees,
            WriteSequence: _sequence);
        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        for (int i = 0; i < _retainedSurfaces.Length; i++)
        {
            if (_retainedSurfaces[i] != nint.Zero)
            {
                AppleRuntime.CFRelease(_retainedSurfaces[i]);
                _retainedSurfaces[i] = nint.Zero;
            }
        }
        if (_waitEvent != nint.Zero)
            AppleRuntime.objc_release(_waitEvent);
        if (_signalEvent != nint.Zero)
            AppleRuntime.objc_release(_signalEvent);
        _exporter.Dispose();
    }
}

/// <summary>
/// <see cref="ISharedGpuSurfaceSourceFactory"/> 的 Metal 实现。
/// </summary>
internal sealed class MetalSharedSurfaceSourceFactory : ISharedGpuSurfaceSourceFactory
{
    private readonly MetalGpuFrameProducer _producer;
    private readonly Microsoft.Extensions.Logging.ILoggerFactory _loggerFactory;

    /// <summary>
    /// 初始化 <see cref="MetalSharedSurfaceSourceFactory"/> 的新实例。
    /// </summary>
    /// <param name="producer">Metal GPU 帧生产者（同时提供共享设备）。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    public MetalSharedSurfaceSourceFactory(MetalGpuFrameProducer producer,
        Microsoft.Extensions.Logging.ILoggerFactory loggerFactory)
    {
        _producer = producer ?? throw new ArgumentNullException(nameof(producer));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    /// <inheritdoc/>
    public SharedGpuHandleKind HandleKind => SharedGpuHandleKind.IOSurfaceRef;

    /// <inheritdoc/>
    public bool IsAvailable => OperatingSystem.IsMacOS() || OperatingSystem.IsIOS();

    /// <inheritdoc/>
    public ISharedGpuSurfaceSource Create(SharedGpuAdapterIdentity? targetAdapter = null)
    {
        if (!IsAvailable)
            throw new NotSupportedException("Metal 共享表面源仅在 macOS / iOS 可用。");
        if (!_producer.IsImportSupported(GpuFrameImportKind.IOSurface) || _producer.DeviceHandle == nint.Zero)
            throw new NotSupportedException("Metal 设备不可用，无法创建共享表面源。");
        return new MetalSharedSurfaceSource(
            _producer, _loggerFactory.CreateLogger<MetalSharedSurfaceSource>());
    }
}
