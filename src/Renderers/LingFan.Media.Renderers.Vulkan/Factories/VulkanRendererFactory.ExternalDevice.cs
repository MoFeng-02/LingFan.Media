using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Vulkan;
using LingFan.Media.Renderers.Shared;
using Silk.NET.Vulkan;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanRendererFactory 的外部设备采用职责段（部分类）：宿主注入共享 VkDevice 时
// 直接采用（仅重解析函数表，不自建不销毁）。Android 上宿主与本库各建一套实例会使
// dma_buf fd 跨实例导入，Adreno 对此有缺陷；统一同 device 后走驱动内部路径。
public sealed unsafe partial class VulkanRendererFactory
{
    /// <summary>尝试采用宿主注入的共享 device；未注入返回 false 走自建路径。</summary>
    private bool TryAdoptExternalDevice()
    {
        if (_externalDevice.Handle == 0 || _externalInstance.Handle == 0) return false;

        VulkanNative.InitBootstrap();
        _deviceLifetime ??= new SharedResourceLifetime(ReleaseOwnedDevice);
        VulkanNative.InitInstance(_externalInstance);
        VulkanNative.InitDevice(_externalDevice, samplerYcbcrFeatureEnabled: true);
        VulkanNative.GetDeviceQueue(_externalDevice, _externalQueueFamilyIndex, 0, out Queue extQueue);

        _instance = _externalInstance;
        _physicalDevice = _externalPhysicalDevice;
        _device = _externalDevice;
        _queue = extQueue;
        _queueFamilyIndex = _externalQueueFamilyIndex;
        // 外部 device 由平台模块自建（LingFan.Media.UI.Avalonia.Android.VulkanDeviceFactory），
        // 设备级已启用 VK_KHR_external_memory_fd / external_semaphore_fd —— 与自建分支同判据置位，
        // 否则 VulkanSharedSurfaceSourceFactory.Create 会因 ExternalSharingEnabled=false 直接抛
        // NotSupportedException。
        _externalSharingEnabled = !OperatingSystem.IsWindows();
        _metalObjectsSharingEnabled = OperatingSystem.IsMacOS() || OperatingSystem.IsIOS();
        // 填充物理设备身份（deviceUUID/deviceLUID），否则 VulkanSharedSurfaceSourceFactory.Create 的
        // 「同 GPU 对齐」校验会因 PhysicalDeviceUuid 为空而抛「UUID 不匹配」（合成器上报了 UUID、
        // 本侧为空数组 则 判不匹配）。统一走 VulkanDeviceSelector.GetPhysicalDeviceIdentity。
        (_physicalDeviceUuid, _physicalDeviceLuid) =
            VulkanDeviceSelector.GetPhysicalDeviceIdentity(_externalPhysicalDevice);
        _renderContext = new RenderContext(
            GPUApiType.Vulkan,
            new GpuDeviceCapabilities("External(宿主共享 Vulkan device)", 0, 0, 0, true, true, -1),
            IntPtr.Zero,
            _externalDevice,
            IntPtr.Zero,
            _externalPhysicalDevice,
            _externalQueueFamilyIndex,
            graphicsQueueFamilyIndex: _externalQueueFamilyIndex);
        _deviceReady = true; // 发布哨兵最后写
        _logger.LogInformation(
            "Vulkan 采用宿主注入的共享 device（同 device 零拷贝）：VkDevice=0x{Device:X} VkInstance=0x{Instance:X} 队列族={Family}",
            _externalDevice.Handle, _externalInstance.Handle, _externalQueueFamilyIndex);
        return true;
    }
}