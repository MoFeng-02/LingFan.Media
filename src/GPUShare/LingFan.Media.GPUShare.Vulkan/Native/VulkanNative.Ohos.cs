namespace LingFan.Media.GPUShare.Vulkan;

/// <summary>
/// OpenHarmony 专用 Vulkan 扩展绑定（VK_OHOS_surface / vkCreateSurfaceOHOS）。
/// 结构体复用 Silk.NET 的 <c>SurfaceCreateInfoOHOS</c>（sType/pNext/flags/window，Window 为 OHNativeWindow* 指针值）；
/// 仅 OpenHarmony 运行时解析函数指针，其它平台为 null。
/// </summary>
public static unsafe partial class VulkanNative
{
    private static delegate* unmanaged[Stdcall]<Instance, SurfaceCreateInfoOHOS*, AllocationCallbacks*, SurfaceKHR*, Result> _createSurfaceOHOS;
    private static delegate* unmanaged[Stdcall]<PhysicalDevice, SurfaceKHR, uint, uint*, Result> _getPhysicalDeviceSurfaceSupportKHR;

    /// <summary>是否已解析 vkCreateSurfaceOHOS（实例创建时启用了 VK_OHOS_surface 才非空）。</summary>
    public static bool HasOhosSurface => _createSurfaceOHOS != null;

    /// <summary>用 OHNativeWindow 创建 OpenHarmony Vulkan 表面（vkCreateSurfaceOHOS）。</summary>
    /// <param name="instance">Vulkan 实例（须启用 VK_OHOS_surface）。</param>
    /// <param name="pCreateInfo">表面创建参数（window 为 OHNativeWindow 指针）。</param>
    /// <param name="pAllocator">分配器（可为 null）。</param>
    /// <param name="pSurface">创建出的表面。</param>
    /// <returns>Vulkan 返回码。</returns>
    public static Result CreateSurfaceOHOS(Instance instance, ref SurfaceCreateInfoOHOS pCreateInfo,
        AllocationCallbacks* pAllocator, out SurfaceKHR pSurface)
    {
        if (_createSurfaceOHOS == null)
            throw new InvalidOperationException("vkCreateSurfaceOHOS 不可用（需 OpenHarmony 且实例启用 VK_OHOS_surface）。");
        fixed (SurfaceCreateInfoOHOS* p = &pCreateInfo)
        {
            SurfaceKHR tmp;
            var r = _createSurfaceOHOS(instance, p, pAllocator, &tmp);
            pSurface = tmp;
            return r;
        }
    }

    /// <summary>查询物理设备的队列族是否支持向给定表面呈现（vkGetPhysicalDeviceSurfaceSupportKHR）。</summary>
    /// <param name="physicalDevice">物理设备。</param>
    /// <param name="surface">表面。</param>
    /// <param name="queueFamilyIndex">队列族索引。</param>
    /// <param name="supported">是否支持呈现。</param>
    /// <returns>Vulkan 返回码。</returns>
    public static Result GetPhysicalDeviceSurfaceSupportKHR(PhysicalDevice physicalDevice, SurfaceKHR surface,
        uint queueFamilyIndex, out bool supported)
    {
        if (_getPhysicalDeviceSurfaceSupportKHR == null)
            throw new InvalidOperationException("vkGetPhysicalDeviceSurfaceSupportKHR 不可用（实例未启用 VK_KHR_surface）。");
        uint tmp;
        var r = _getPhysicalDeviceSurfaceSupportKHR(physicalDevice, surface, queueFamilyIndex, &tmp);
        supported = tmp != 0;
        return r;
    }
}
