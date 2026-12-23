using System.Runtime.InteropServices;

namespace LingFan.Media.GPUShare.Vulkan;

// VulkanNative 的 Sync 功能域包装方法（部分类，由 VulkanNative.cs 按域拆分，编译期等价）。
// 函数指针字段与三阶段初始化在 VulkanNative.cs；签名对齐 Silk.NET Vk / Khr*，调用点仅改名。
public static unsafe partial class VulkanNative
{
    /// <summary>创建信号量（vkCreateSemaphore；GPU 队列间同步，外部导出形态经 pNext 声明）。</summary>
    public static unsafe Result CreateSemaphore(Device device, ref SemaphoreCreateInfo pCreateInfo, AllocationCallbacks* pAllocator, out Semaphore pSemaphore)
    {
        fixed (SemaphoreCreateInfo* p = &pCreateInfo)
        {
            Semaphore tmp;
            var r = _createSemaphore(device, p, pAllocator, &tmp);
            pSemaphore = tmp;
            return r;
        }
    }

    /// <summary>销毁信号量（vkDestroySemaphore；调用方须确保无在途等待/信号操作）。</summary>
    public static unsafe void DestroySemaphore(Device device, Semaphore semaphore, AllocationCallbacks* pAllocator)
        => _destroySemaphore(device, semaphore, pAllocator);

    /// <summary>
    /// 等待指定外部 <c>VkDevice</c> 的所有队列工作完成；函数指针按传入设备解析，不依赖本类绑定的共享设备。
    /// </summary>
    public static unsafe Result WaitDeviceIdle(nint device)
    {
        if (device == 0)
            throw new ArgumentException("Target Vulkan device handle must be non-zero.", nameof(device));
        nint proc = GetDeviceProcAddress(device, "vkDeviceWaitIdle");
        if (proc == 0)
            throw new InvalidOperationException("Target Vulkan device does not expose vkDeviceWaitIdle.");
        return ((delegate* unmanaged[Stdcall]<Device, Result>)proc)(new Device(device));
    }

    /// <summary>关闭 POSIX 文件描述符。</summary>
    public static void CloseFd(int fd)
    {
        if (fd >= 0)
            _ = PosixClose(fd);
    }

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int PosixClose(int fd);

    /// <summary>创建围栏（vkCreateFence；GPU->CPU 完成通知）。</summary>
    public static unsafe Result CreateFence(Device device, FenceCreateInfo* pCreateInfo, AllocationCallbacks* pAllocator, out Fence pFence)
    {
        Fence tmp;
        var r = _createFence(device, pCreateInfo, pAllocator, &tmp);
        pFence = tmp;
        return r;
    }

    /// <summary>销毁围栏（vkDestroyFence；调用方须确保无在途等待）。</summary>
    public static unsafe void DestroyFence(Device device, Fence fence, AllocationCallbacks* pAllocator)
        => _destroyFence(device, fence, pAllocator);

    /// <summary>CPU 阻塞等待围栏（vkWaitForFences；timeout 纳秒，waitAll 非 0 须全部 signaled）。</summary>
    public static unsafe Result WaitForFences(Device device, uint fenceCount, Fence* pFences, uint waitAll, ulong timeout)
        => _waitForFences(device, fenceCount, pFences, waitAll, timeout);

    /// <summary>非阻塞查询围栏是否已完成。</summary>
    /// <param name="device">逻辑设备。</param>
    /// <param name="fence">待查询围栏。</param>
    /// <returns>Success 表示已 signaled，NotReady 表示仍在执行。</returns>
    public static unsafe Result GetFenceStatus(Device device, Fence fence)
    {
        nint proc = GetDeviceProcAddress((nint)device.Handle, "vkGetFenceStatus");
        if (proc == 0) throw new InvalidOperationException("当前 Vulkan 设备未提供 vkGetFenceStatus。");
        return ((delegate* unmanaged[Stdcall]<Device, Fence, Result>)proc)(device, fence);
    }

    /// <summary>复位围栏为 unsignaled（vkResetFences；复用前必须复位）。</summary>
    public static unsafe Result ResetFences(Device device, uint fenceCount, Fence* pFences)
        => _resetFences(device, fenceCount, pFences);

    /// <summary>把 VkSemaphore 导出为 Windows HANDLE（外部信号量 NT 句柄）。</summary>
    public static unsafe Result GetSemaphoreWin32HandleKHR(Device device, SemaphoreGetWin32HandleInfoKHR* pInfo, out nint handle)
    {
        if (_getSemaphoreWin32HandleKHR == null)
            throw new InvalidOperationException("VulkanNative 未解析 vkGetSemaphoreWin32HandleKHR（请确认已启用 VK_KHR_external_semaphore_win32）。");
        void* h;
        Result r = _getSemaphoreWin32HandleKHR(device, pInfo, &h);
        handle = (nint)h;
        return r;
    }

    /// <summary>把 VkSemaphore 导出为 POSIX 文件描述符（外部信号量 fd 句柄）。</summary>
    public static unsafe Result GetSemaphoreFdKHR(Device device, SemaphoreGetFdInfoKHR* pInfo, out int fd)
    {
        if (_getSemaphoreFdKHR == null)
            throw new InvalidOperationException("VulkanNative 未解析 vkGetSemaphoreFdKHR（请确认已启用 VK_KHR_external_semaphore_fd）。");
        int f;
        Result r = _getSemaphoreFdKHR(device, pInfo, &f);
        fd = f;
        return r;
    }

    // UTF-8 字符串 / 字符串数组 marshalling（替代 SilkMarshal.StringToPtr / StringArrayToPtr / Free）
}
