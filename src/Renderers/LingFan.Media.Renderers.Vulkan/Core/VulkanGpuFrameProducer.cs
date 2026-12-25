using System;
using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.Vulkan;

/// <summary>
/// Vulkan 零拷贝帧生产者：把解码后端原生输出（Windows D3D11 共享句柄 / Linux VAAPI dma_buf）
/// 经 Vulkan 外部内存导入为 VkImage（<see cref="VulkanImageResource"/>），实现零拷贝上屏。
/// </summary>
/// <remarks>
/// <para>注册为 <see cref="IGpuFrameProducer"/>，供解码器经中立桥调用，严守依赖倒置（后端不感知 Vulkan 绑定细节）。</para>
/// <para><b>导入机制</b>：创建带 VK_KHR_external_memory 的 VkImage，经 vkAllocateMemory +
/// <c>ImportMemoryWin32HandleInfoKHR</c>（Windows）/ <c>ImportMemoryFdInfoKHR</c>（Linux）绑定原生共享句柄，
/// vkBindImageMemory 后即为零拷贝 Vulkan 纹理，由 <see cref="VulkanRenderer.BlitVulkanImageResource(VulkanImageResource, Image)"/> 直接 blit 到 SwapChain。</para>
/// <para><b>能力自报 + 行为副作用双判据（S_OK不等于被接受）</b>：扩展不可用 / 句柄无效 / 导入失败 ->
/// <see cref="TryImport"/> 返回 <see langword="false"/>，调用方回落软解并计入 CPU 拷贝统计，不虚报"已就绪"。</para>
/// <para><b>AOT</b>：VulkanNative 为零反射绑定（vkGetDeviceProcAddr 解析外部内存函数指针）；
/// 无 [DllImport]/[ComImport]/反射；跨平台经 OperatingSystem.IsXxx() 运行时分发，无 #if。</para>
/// <para><b>支持范围</b>：Windows(D3D11->VK) + Linux(VAAPI->VK) + Android(AHB->VK，外部格式 YCbCr 采样转换)。
/// Apple(IOSurface) 为后续端点，当前返回 false（调用方回落软解），不阻断播放。</para>
    /// <para><b>多切片</b>：按 <see cref="GpuFrameImportSource.ArrayLayers"/> 创建整数组 VkImage，并据
    /// <see cref="GpuFrameImportSource.SubresourceIndex"/> 在 <see cref="VulkanRenderer.BlitVulkanImageResource(VulkanImageResource, Image)"/>
    /// 选 <c>baseArrayLayer</c>，正确处理 D3D11VA 纹理数组（切片索引=avFrame-&gt;data[1]）。</para>
/// <para><b>句柄所有权契约（单一责任人）</b>：原生共享句柄（NT HANDLE / dma_buf fd）的所有权自
/// <see cref="TryImport"/> 调用起转移至本生产者；无论导入成功或失败，生产者均在返回前
/// 经 <c>CloseHandle</c>（NT HANDLE）/ close（fd）关闭句柄（导入成功后资源引用已由 VkImage/VkDeviceMemory 持有，
/// 关闭句柄不销毁资源）。调用方（解码器）导出句柄后<b>不得</b>再关闭，避免双关。
/// Android AHardwareBuffer 为<b>例外</b>：AHB 指针由调用方借用（不转移所有权），生产者不 acquire/release/关闭，
/// 调用方在 TryImport 返回后自行释放 AImage/AHB 引用（详见 <c>TryImportAndroidAHardwareBuffer</c>）。</para>
/// </remarks>
public sealed unsafe partial class VulkanGpuFrameProducer : IGpuFrameProducer, IDisposable
{
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly ILogger? _logger;
    private readonly SharedResourceLifetime _deviceLifetime;
    private readonly SharedResourceLifetime _operationsLifetime;
    private int _disposeRequested;

    // NV12 导入转码资源（惰性创建，随生产者生命周期在 Dispose 释放；device/physicalDevice 为共享、不拥有）
    private VulkanNv12ToRgbaConverter? _converter;
    // Android AHB（外部格式 YCbCr）导入转码资源（惰性创建，随生产者生命周期在 Dispose 释放）
    private VulkanYcbcrToRgbaConverter? _ycbcrConverter;
    private VulkanRgbaToRgbaConverter? _rgbaConverter;
    private CommandPool _commandPool;          // 默认 Handle==0：未创建
    private Queue _graphicsQueue;             // 默认 Handle==0：未创建
    private uint _graphicsQueueFamily = uint.MaxValue;
    private readonly ImportCommandSlot[] _convertCommands = [new(), new(), new()];
    private int _convertCommandIndex;

    internal sealed class ImportCommandSlot
    {
        internal CommandBuffer Command;
        internal Fence Fence;
        internal bool InFlight;
        internal Action? Release;
        internal Action? Abort;
    }

    // RGBA GPU->CPU 回读（Android Skia 合成路径消费 GPU 帧）
    // 独立命令池/命令缓冲/栅栏/staging buffer：与解码线程的 YCbCr/NV12 转换命令资源完全隔离。
    // 提交共用同一图形队列 —— VkQueue 非线程安全（vkQueueSubmit/QueueWaitIdle 须宿主同步），
    // 故与转换路径共享 _queueGate 串行化提交段（两段均为毫秒级，30fps 下无争用压力）。
    private readonly object _queueGate;
    private readonly object _importGate = new();
    private readonly Func<bool> _drainImports;
    private bool _disposed;
    private CommandPool _readbackCommandPool;
    private CommandBuffer _readbackCommandBuffer;
    private CommandBuffer _copyCommandBuffer;
    private CommandPool _copyCommandPool;
    private Fence _readbackFence;
    private Buffer _readbackStagingBuffer;
    private DeviceMemory _readbackStagingMemory;
    private void* _readbackStagingMapped;
    private ulong _readbackStagingSize;

    // 零拷贝导入诊断：仅前 3 次导入失败打印具体失败步骤 + Vulkan Result 码，避免逐帧刷屏。
    private int _diagRemain = 3;
    // AHB 首帧进入日志标记：仅首帧打印一次，与解码器侧 [AHB-TRACE] 日志对照可判断导入进行到的阶段（避免逐帧刷屏）。
    private bool _ahbEntryLogged;

    /// <inheritdoc/>
    public GPUApiType ApiType => GPUApiType.Vulkan;

    /// <summary>
    /// 预检导入能力（解码器据此决定是否启用对应零拷贝路径，如 Android ImageReader Surface configure）。
    /// Android AHB 双判据：VK_ANDROID_external_memory_android_hardware_buffer 扩展已启用（函数可解析）
    /// <b>且</b> samplerYcbcrConversion 特性已在设备创建期启用（HasSamplerYcbcrConversion 双判据——
    /// 特性未启用时 YCbCr 采样属规范违规，驱动未定义行为可致进程级原生崩溃，绝不可走）。
    /// </summary>
    public bool IsImportSupported(GpuFrameImportKind kind) => kind switch
    {
        GpuFrameImportKind.AndroidHardwareBuffer => OperatingSystem.IsAndroid()
            && VulkanNative.HasAndroidHardwareBufferProperties
            && VulkanNative.HasSamplerYcbcrConversion,
        GpuFrameImportKind.D3D11SharedHandle => OperatingSystem.IsWindows(),
        GpuFrameImportKind.LinuxDmaBufFd => OperatingSystem.IsLinux(),
        _ => false,
    };

    /// <summary>初始化 <see cref="VulkanGpuFrameProducer"/> 的新实例。</summary>
    /// <param name="device">共享 Vulkan 逻辑设备（借用引用，本生产者 Dispose 不销毁）。</param>
    /// <param name="physicalDevice">共享 Vulkan 物理设备（借用引用，本生产者 Dispose 不销毁）。</param>
    /// <param name="queue">工厂实际使用的图形队列。</param>
    /// <param name="queueFamilyIndex">实际图形队列族索引。</param>
    /// <param name="logger">可选日志器。</param>
    /// <param name="queueGate">与渲染器共享的队列提交锁。</param>
    public VulkanGpuFrameProducer(Device device, PhysicalDevice physicalDevice,
        Queue queue, uint queueFamilyIndex, ILogger? logger, object queueGate)
        : this(device, physicalDevice, queue, queueFamilyIndex, logger, queueGate,
            DefaultQueueSubmit, static () => true, null)
    {
    }

    /// <summary>创建使用可替换提交与在途排空边界的生产者，供不创建 GPU 设备的契约测试使用。</summary>
    /// <param name="device">共享 Vulkan 逻辑设备。</param>
    /// <param name="physicalDevice">共享 Vulkan 物理设备。</param>
    /// <param name="queue">实际图形队列。</param>
    /// <param name="queueFamilyIndex">实际图形队列族索引。</param>
    /// <param name="logger">可选日志器。</param>
    /// <param name="queueGate">共享队列锁。</param>
    /// <param name="queueSubmit">提交转换命令的边界。</param>
    /// <param name="drainImports">槽排空后的额外在途工作回收回调。</param>
    /// <param name="deviceLifetime">共享设备租约；为空时仅供不执行原生调用的测试使用。</param>
    internal VulkanGpuFrameProducer(Device device, PhysicalDevice physicalDevice,
        Queue queue, uint queueFamilyIndex, ILogger? logger, object queueGate,
        QueueSubmitDelegate queueSubmit, Func<bool> drainImports, SharedResourceLifetime? deviceLifetime)
    {
        _device = device;
        _physicalDevice = physicalDevice;
        _graphicsQueue = queue;
        _graphicsQueueFamily = queueFamilyIndex;
        _queueGate = queueGate ?? throw new ArgumentNullException(nameof(queueGate));
        _deviceLifetime = deviceLifetime ?? new SharedResourceLifetime(static () => { });
        _deviceLifetime.Retain();
        _operationsLifetime = new SharedResourceLifetime(DisposeCore);
        _queueSubmit = queueSubmit ?? throw new ArgumentNullException(nameof(queueSubmit));
        ArgumentNullException.ThrowIfNull(drainImports);
        _drainImports = () =>
        {
            foreach (ImportCommandSlot slot in _convertCommands)
                if (!ReclaimImportSlot(slot, block: true))
                    return false;
            return drainImports();
        };
        _logger = logger;
    }

    /// <inheritdoc/>
    public unsafe bool TryImport(GpuFrameImportSource source, out IGpuTextureResource? texture)
    {
        texture = null;
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);
        lock (_importGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ReclaimCompletedImports();
            return TryImportCore(source, out texture);
        }
    }

    private unsafe bool TryImportCore(GpuFrameImportSource source, out IGpuTextureResource? texture)
    {
        texture = null;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (source.Handle == IntPtr.Zero)
            {
                source.LifetimeOwner?.Dispose(); // 失败出口：钉扎所有者归生产者释放（契约）
                return false;
            }
            if (source.Width <= 0 || source.Height <= 0)
            {
                CloseUnconsumedHandle(source); // 早退出口：句柄未被消费，须关闭防泄漏（单一责任人；AHB 借用例外）
                source.LifetimeOwner?.Dispose();
                return false;
            }

            bool ok;
            // Android AHB（YUV 外部格式）：先于 NV12 格式分支——AHB 句柄经
            // VK_ANDROID_external_memory_android_hardware_buffer 导入（UNDEFINED + externalFormat + YCbCr 采样），
            // 与共享句柄 / dma_buf 的 NV12 导入语义不同，不可落入 TryImportNv12。
            if (OperatingSystem.IsAndroid() && source.Kind == GpuFrameImportKind.AndroidHardwareBuffer)
                ok = TryImportAndroidAHardwareBuffer(source, out texture);
            else if (source.Format is PixelFormat.NV12 or PixelFormat.P010)
                // 双平面 YUV 外部纹理（VAAPI·Android NV12/P010 / D3D11VA NV12 共享句柄）：导入为对应位深的
                // 双平面 VkImage -> GPU 内转 RGBA（零 CPU 拷贝）-> 交付 RGBA VulkanImageResource。须先于 RGBA 分支。
                ok = TryImportNv12(source, out texture);
            else if (OperatingSystem.IsWindows() && source.Kind == GpuFrameImportKind.D3D11SharedHandle)
                ok = TryImportWin32(source, out texture);
            else if (OperatingSystem.IsLinux() && source.Kind == GpuFrameImportKind.LinuxDmaBufFd)
                ok = TryImportLinux(source, out texture);
            else
            {
                // iOS：后续端点（IOSurface），当前回落软解。
                CloseUnconsumedHandle(source); // 不支持端点出口：句柄未被消费，须关闭防泄漏（单一责任人；AHB 借用例外）
                ok = false;
            }

            // 失败出口统一释放钉扎所有者（契约）。成功路径：直接导入把所有者挂接纹理寿命；
            // NV12 转换路径在转换完成、源图像销毁后即归还（RGBA 产物独立于源内存）。
            // 钉扎所有者均为 SafeHandle 系（释放幂等），重复 Dispose 安全。
            if (!ok) source.LifetimeOwner?.Dispose();
            return ok;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex,
                "Vulkan 零拷贝导入失败，调用方按既定回退策略处理。");
            if (texture is not null)
            {
                texture.Dispose(); // 已挂接的钉扎所有者随纹理释放一并归还
                texture = null;
            }
            else
            {
                source.LifetimeOwner?.Dispose();
            }
            return false;
        }
    }

    /// <summary>
    /// 释放 NV12 转码资源（命令池 + 中性转换器）。device/physicalDevice 为共享引用，不在此销毁。
    /// 由 DI 容器在 Singleton 生命周期结束时调用（接口 <see cref="IGpuFrameProducer"/> 不继承 <see cref="IDisposable"/>，
    /// 但具体类型实现后容器仍会释放）。
    /// </summary>
    internal unsafe void DisposeCore()
    {
        lock (_operationsLifetime.SyncRoot)
        lock (_importGate)
        lock (_queueGate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseImportFences();
        }
        if (_commandPool.Handle != 0)
        {
            VulkanNative.DestroyCommandPool(_device, _commandPool, null);
            _commandPool = default;
        }

        // 回读资源（staging 持久映射，先 Unmap 再销毁；命令池销毁级联释放其命令缓冲）
        if (_readbackStagingBuffer.Handle != 0)
        {
            VulkanNative.UnmapMemory(_device, _readbackStagingMemory);
            VulkanNative.DestroyBuffer(_device, _readbackStagingBuffer, null);
            VulkanNative.FreeMemory(_device, _readbackStagingMemory, null);
            _readbackStagingBuffer = default;
            _readbackStagingMemory = default;
            _readbackStagingMapped = null;
            _readbackStagingSize = 0;
        }
        if (_copyCommandPool.Handle != 0)
        {
            VulkanNative.DestroyCommandPool(_device, _copyCommandPool, null);
            _copyCommandPool = default;
            _copyCommandBuffer = default;
        }
        if (_readbackFence.Handle != 0)
        {
            VulkanNative.DestroyFence(_device, _readbackFence, null);
            _readbackFence = default;
        }
        if (_readbackCommandPool.Handle != 0)
        {
            VulkanNative.DestroyCommandPool(_device, _readbackCommandPool, null);
            _readbackCommandPool = default;
        }

        _converter?.Dispose();
        _converter = null;
        _ycbcrConverter?.Dispose();
        _ycbcrConverter = null;
        _rgbaConverter?.Dispose();
        _rgbaConverter = null;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0) return;
        _operationsLifetime.Release();
        _deviceLifetime.Release();
    }

    internal VulkanImageResource CreateResourceForLifetimeTest()
        => new(_deviceLifetime, default, default, default, 1, 1, PixelFormat.BGRA32,
            operationsLifetime: _operationsLifetime);

    internal bool OperationResourcesDisposedForTest => _disposed;
}
