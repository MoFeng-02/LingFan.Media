using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using LingFan.Media.Renderers.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Metal 零拷贝帧生产者 + 设备上下文：把解码侧 IOSurface 经 CVMetalTextureCache 零拷贝映射为
/// MTLTexture（<see cref="MetalIOSurfaceTextureResource"/>），并以共享 MTLDevice 供解码器对齐。
/// </summary>
/// <remarks>
/// <para>同时实现 <see cref="IGpuFrameProducer"/>（解码侧导入桥）与 <see cref="IGpuDeviceContext"/>
/// （消费侧设备查询）：Metal 没有独立的 device context 对象，二者共享同一 MTLDevice。
/// 注册为 Singleton（工厂持有），非 Apple 平台不实例化。</para>
/// <para><b>能力自报与失败判据</b>：<see cref="IsImportSupported"/> 仅在 Apple 运行时
/// 且设备/缓存创建成功时报 IOSurface 支持；<see cref="TryImport"/> 任一步失败返回 false 并
/// 释放已得引用与寿命钉扎所有者，调用方回落软解。</para>
/// <para><b>所有权</b>：MTLDevice（MTLCreateSystemDefaultDevice +1）与 CVMetalTextureCache（+1）
/// 由本类持有，Dispose 释放；命令队列（newCommandQueue +1）同理。产出纹理各自持有 IOSurface
/// 独立引用与寿命钉扎所有者（见 <see cref="GpuFrameImportSource.LifetimeOwner"/>）。</para>
/// <para><b>设备对齐</b>：本上下文与各 MetalRenderer Attach 时的 MetalContext 均取系统默认设备
/// （Apple 单 GPU 常态；多 GPU 场景由 CAMetalLayer 宿主 device 决定，IOSurface 跨同机 GPU 可共享）。
/// 解码器无需按 LUID 对齐（Apple 无 DXGI 适配器枚举），<see cref="IGpuFrameProducer.DecodeAdapterLuidHint"/> 保持 null。</para>
/// <para><b>AOT 兼容</b>：sealed 类，零反射；全部经 Apple.Shared [LibraryImport] 绑定。</para>
/// </remarks>
public sealed class MetalGpuFrameProducer : IGpuFrameProducer, IGpuDeviceContext, IDisposable
{
    private readonly SharedResourceLifetime _deviceLifetime;
    private readonly ILogger? _logger;
    private readonly object _gate = new();
    private nint _device;   // MTLDevice*（+1）
    private nint _queue;    // MTLCommandQueue*（+1，回读命令用）
    private nint _cache;    // CVMetalTextureCacheRef（+1）
    private bool _initialized;
    private bool _disposed;
    private int _disposeRequested;
    private int _diagRemain = 3; // 导入失败诊断限流：仅前 3 次打印

    /// <summary>初始化生产者（不触碰原生；设备延迟到 <see cref="EnsureDevice"/>）。</summary>
    /// <param name="logger">日志器（可为 null）。</param>
    public MetalGpuFrameProducer(ILogger? logger = null)
    {
        _logger = logger;
        _deviceLifetime = new SharedResourceLifetime(ReleaseDevice);
    }

    /// <inheritdoc/>
    public GPUApiType ApiType => GPUApiType.Metal;

    /// <inheritdoc/>
    public IntPtr DeviceHandle => _device;

    /// <inheritdoc/>
    public IntPtr ContextHandle => nint.Zero; // Metal 无独立 device context 对象

    /// <inheritdoc/>
    public object? SharedDevice => null; // 消费方经 DeviceHandle 按 ApiType 分派（nint 形态）

    /// <inheritdoc/>
    public object? SharedPhysicalDevice => null;

    /// <inheritdoc/>
    public uint VideoQueueFamilyIndex => uint.MaxValue;

    /// <inheritdoc/>
    public uint GraphicsQueueFamilyIndex => uint.MaxValue;

    /// <inheritdoc/>
    public bool IsInitialized => _initialized;

    /// <inheritdoc/>
    public bool IsImportSupported(GpuFrameImportKind kind)
    {
        if (kind != GpuFrameImportKind.IOSurface) return false;
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst()) return false;
        return EnsureDevice();
    }

    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        EnsureDevice(); // 同步原生创建，无 I/O await（非伪异步）
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public GpuDeviceCapabilities GetCapabilities()
    {
        string name = "Apple Metal";
        if (_device != nint.Zero)
        {
            nint nsName = AppleRuntime.objc_msgSend(_device, AppleRuntime.Sel("name"));
            if (nsName != nint.Zero)
            {
                nint utf8 = AppleRuntime.objc_msgSend(nsName, AppleRuntime.Sel("UTF8String"));
                if (utf8 != nint.Zero)
                    name = System.Runtime.InteropServices.Marshal.PtrToStringUTF8(utf8) ?? name;
            }
        }
        // Apple 统一内存架构：无专用显存概念，统一内存计为共享；VideoToolbox 硬解由系统保证。
        return new GpuDeviceCapabilities(name, 0, 0, 16384, true, true, -1);
    }

    /// <inheritdoc/>
    public bool TryImport(GpuFrameImportSource source, out IGpuTextureResource? texture)
    {
        texture = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (source.Kind != GpuFrameImportKind.IOSurface || source.Handle == nint.Zero)
            {
                source.LifetimeOwner?.Dispose(); // 失败：钉扎所有者归生产者释放（契约）
                return false;
            }
            if (!EnsureDevice())
            {
                source.LifetimeOwner?.Dispose(); // 同上
                return false;
            }

            texture = new MetalIOSurfaceTextureResource(
                _deviceLifetime, _device, _queue, _cache, source.Handle,
                source.Width, source.Height, source.Format, source.LifetimeOwner);
            // 成功：LifetimeOwner 已挂接纹理寿命，本方法不再释放
            return true;
        }
        catch (Exception ex)
        {
            if (_diagRemain > 0)
            {
                _diagRemain--;
                _logger?.LogWarning("[METAL-IMPORT] IOSurface 导入失败（回落软解）: {Message}", ex.Message);
            }
            source.LifetimeOwner?.Dispose(); // 失败：钉扎所有者归生产者释放（契约）
            texture = null;
            return false;
        }
    }

    /// <summary>确保 MTLDevice / 命令队列 / 纹理缓存就绪（幂等；失败如实返回 false）。</summary>
    private bool EnsureDevice()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_initialized) return true;
            if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst()) return false;

            nint pool = AppleRuntime.objc_autoreleasePoolPush();
            try
            {
                _device = AppleRuntime.MTLCreateSystemDefaultDevice(); // +1
                if (_device == nint.Zero)
                {
                    _logger?.LogWarning("[METAL-IMPORT] MTLCreateSystemDefaultDevice 返回 null（无 Metal 设备）。");
                    return false;
                }
                _queue = AppleRuntime.objc_msgSend(_device, AppleRuntime.Sel("newCommandQueue")); // +1
                int st = AppleRuntime.CVMetalTextureCacheCreate(nint.Zero, nint.Zero, _device, nint.Zero, out _cache);
                if (st != AppleRuntime.noErr || _cache == nint.Zero || _queue == nint.Zero)
                {
                    _logger?.LogWarning("[METAL-IMPORT] CVMetalTextureCache/命令队列创建失败 (status={Status})。", st);
                    ReleaseNative();
                    return false;
                }
                _initialized = true;
                _logger?.LogInformation("[METAL-IMPORT] Metal 零拷贝生产者就绪: device={Device} cache={Cache}", _device, _cache);
                return true;
            }
            finally
            {
                AppleRuntime.objc_autoreleasePoolPop(pool);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) == 0)
            _deviceLifetime.Release();
    }

    private void ReleaseDevice()
    {
        lock (_gate)
        {
            _disposed = true;
            ReleaseNative();
            _initialized = false;
        }
    }

    private void ReleaseNative()
    {
        if (_cache != nint.Zero) { AppleRuntime.CFRelease(_cache); _cache = nint.Zero; }
        if (_queue != nint.Zero) { AppleRuntime.objc_release(_queue); _queue = nint.Zero; }
        if (_device != nint.Zero) { AppleRuntime.objc_release(_device); _device = nint.Zero; }
    }
}
