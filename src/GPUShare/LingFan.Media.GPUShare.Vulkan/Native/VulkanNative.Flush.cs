namespace LingFan.Media.GPUShare.Vulkan;

/// <summary>
/// <see cref="VulkanNative"/> 的映射内存 flush 绑定（部分类）。
/// </summary>
/// <remarks>
/// <para><c>vkFlushMappedMemoryRanges</c> 把 host 写入从 CPU 缓存刷到设备可见内存。
/// HOST_COHERENT 内存规范上免 flush，但 HOST_CACHED 类型在部分驱动上
/// 解码引擎读取路径依赖显式 flush（官方 Vulkan-Video-Samples 的 CommitBuffer 同口径）。</para>
/// <para>AOT 兼容：源生成式函数指针，经 vkGetDeviceProcAddr 解析。</para>
/// </remarks>
public static unsafe partial class VulkanNative
{
    private static unsafe delegate* unmanaged[Stdcall]<Device, uint, MappedMemoryRange*, Result> _flushMappedMemoryRanges;
    private static bool _flushTried;

    /// <summary>解析 flush 命令（幂等；设备级函数，须在设备创建后调用）。</summary>
    /// <param name="device">已创建的逻辑设备。</param>
    public static unsafe void InitFlushDevice(Device device)
    {
        if (_flushTried) return;
        lock (_loadLock)
        {
            if (_flushTried) return;
            _flushMappedMemoryRanges = (delegate* unmanaged[Stdcall]<Device, uint, MappedMemoryRange*, Result>)
                vkGetDeviceProcAddr(device.Handle, "vkFlushMappedMemoryRanges");
            _flushTried = true;
        }
    }

    /// <summary>flush 命令是否可用。</summary>
    public static bool HasFlushMappedMemoryRanges => _flushMappedMemoryRanges != null;

    /// <summary>把映射内存区间的 host 写入刷到设备可见（不可用时静默跳过）。</summary>
    /// <param name="device">逻辑设备。</param>
    /// <param name="memory">已映射的设备内存。</param>
    /// <param name="offset">区间起点。</param>
    /// <param name="size">区间长度。</param>
    public static unsafe void FlushMappedMemory(Device device, DeviceMemory memory, ulong offset, ulong size)
    {
        if (_flushMappedMemoryRanges == null) return;
        MappedMemoryRange range = new()
        {
            SType = StructureType.MappedMemoryRange,
            PNext = null,
            Memory = memory,
            Offset = offset,
            Size = size,
        };
        _flushMappedMemoryRanges(device, 1, &range);
    }
}