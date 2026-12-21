using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.GPUShare.Vulkan;
using Silk.NET.Vulkan;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// OpenHarmony Vulkan 表面探针：用 XComponent 的 OHNativeWindow 经 vkCreateSurfaceOHOS 建表面，
/// 查询表面能力并创建 swapchain，清一帧纯色并呈现，验证模拟器上的 Vulkan 上屏通路。
/// 报告写 dir/vulkan-surface-report.txt。
/// </summary>
public static unsafe partial class ProbeVulkanSurface
{
    /// <summary>探测 Vulkan OHOS 表面创建与呈现。</summary>
    /// <param name="windowPtr">OHNativeWindow 指针（NAPI 壳由 XComponent surfaceId 建立）。</param>
    /// <param name="dirPtr">输出目录（UTF-8）。</param>
    /// <returns>0=已呈现一帧；1=通路某步失败（详见报告）；-1=参数缺失；-2=异常。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_vulkan_surface")]
    public static int Run(nint windowPtr, nint dirPtr)
    {
        string? dir = null;
        var sb = new StringBuilder();
        try
        {
            dir = Marshal.PtrToStringUTF8(dirPtr);
            sb.AppendLine("=== OpenHarmony Vulkan OHOS surface probe ===");
            sb.AppendLine($"time={DateTime.Now:yyyy-MM-dd HH:mm:ss} window=0x{windowPtr:X}");
            if (string.IsNullOrEmpty(dir)) return -1;
            if (windowPtr == 0)
            {
                sb.AppendLine("window=NULL（XComponent 尚未创建）");
                return Finish(dir, sb, 1);
            }

            VulkanNative.InitBootstrap();
            string[] exts = VulkanNative.EnumerateInstanceExtensionNames();
            string[] wanted = ["VK_KHR_surface", "VK_OHOS_surface"];
            string[] enabled = [.. exts.Intersect(wanted)];
            sb.AppendLine($"enabling instance extensions: {string.Join(", ", enabled)}");

            var appInfo = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                ApiVersion = (uint)((1 << 22) | (3 << 12)),
            };
            nint extPtr = VulkanNative.StringArrayToPtr(enabled);
            var instInfo = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                PApplicationInfo = &appInfo,
                EnabledExtensionCount = (uint)enabled.Length,
                PpEnabledExtensionNames = (byte**)extPtr,
            };
            Instance instance = default;
            Result r;
            try { r = VulkanNative.CreateInstance(ref instInfo, null, out instance); }
            finally { VulkanNative.FreeStringArrayPtr(extPtr); }
            sb.AppendLine($"vkCreateInstance: {r}");
            if (r != Result.Success) return Finish(dir, sb, 1);

            VulkanNative.InitInstance(instance);
            sb.AppendLine($"HasOhosSurface={VulkanNative.HasOhosSurface}");

            var createInfo = new SurfaceCreateInfoOHOS { SType = (StructureType)1000685000, Window = (nint*)windowPtr };
            r = VulkanNative.CreateSurfaceOHOS(instance, ref createInfo, null, out SurfaceKHR surface);
            sb.AppendLine($"vkCreateSurfaceOHOS: {r} surface=0x{surface.Handle:X}");
            if (r != Result.Success)
            {
                VulkanNative.DestroyInstance(instance, null);
                return Finish(dir, sb, 1);
            }

            uint devCount = 0;
            VulkanNative.EnumeratePhysicalDevices(instance, ref devCount, null);
            var devices = new PhysicalDevice[devCount];
            fixed (PhysicalDevice* pd = devices) VulkanNative.EnumeratePhysicalDevices(instance, ref devCount, pd);

            PhysicalDevice chosen = default;
            uint qFamily = 0;
            bool found = false;
            for (int i = 0; i < devCount && !found; i++)
            {
                uint qCount = 0;
                VulkanNative.GetPhysicalDeviceQueueFamilyProperties(devices[i], ref qCount, null);
                var qProps = new QueueFamilyProperties[qCount];
                fixed (QueueFamilyProperties* qp = qProps) VulkanNative.GetPhysicalDeviceQueueFamilyProperties(devices[i], ref qCount, qp);
                for (uint q = 0; q < qCount; q++)
                {
                    if ((qProps[q].QueueFlags & QueueFlags.GraphicsBit) == 0) continue;
                    var sr = VulkanNative.GetPhysicalDeviceSurfaceSupportKHR(devices[i], surface, q, out bool supported);
                    sb.AppendLine($"device[{i}] queueFamily[{q}] graphics: surfaceSupport={sr} supported={supported}");
                    if (sr == Result.Success && supported) { chosen = devices[i]; qFamily = q; found = true; break; }
                }
            }
            if (!found)
            {
                sb.AppendLine("没有同时支持图形与呈现的队列族");
                VulkanNative.DestroySurfaceKHR(instance, surface, null);
                VulkanNative.DestroyInstance(instance, null);
                return Finish(dir, sb, 1);
            }

            var caps = new SurfaceCapabilitiesKHR[1];
            r = VulkanNative.GetPhysicalDeviceSurfaceCapabilitiesKHR(chosen, surface, caps);
            ref SurfaceCapabilitiesKHR cap = ref caps[0];
            sb.AppendLine($"caps: result={r} minImage={cap.MinImageCount} maxImage={cap.MaxImageCount} currentExtent={cap.CurrentExtent.Width}x{cap.CurrentExtent.Height} minExtent={cap.MinImageExtent.Width}x{cap.MinImageExtent.Height} maxExtent={cap.MaxImageExtent.Width}x{cap.MaxImageExtent.Height} usage=0x{(uint)cap.SupportedUsageFlags:X} transform={cap.CurrentTransform} composite=0x{(uint)cap.SupportedCompositeAlpha:X}");

            uint fmtCount = 0;
            VulkanNative.GetPhysicalDeviceSurfaceFormatsKHR(chosen, surface, ref fmtCount, (SurfaceFormatKHR*)null);
            var formats = new SurfaceFormatKHR[fmtCount];
            VulkanNative.GetPhysicalDeviceSurfaceFormatsKHR(chosen, surface, ref fmtCount, formats);
            sb.AppendLine("formats: " + string.Join(", ", formats.Select(f => $"{f.Format}/{f.ColorSpace}")));

            uint pmCount = 0;
            VulkanNative.GetPhysicalDeviceSurfacePresentModesKHR(chosen, surface, ref pmCount, (int*)null);
            var pms = new int[pmCount];
            VulkanNative.GetPhysicalDeviceSurfacePresentModesKHR(chosen, surface, ref pmCount, pms);
            sb.AppendLine("presentModes: " + string.Join(",", pms));

            if (fmtCount == 0)
            {
                sb.AppendLine("Surface 无可用格式");
                VulkanNative.DestroySurfaceKHR(instance, surface, null);
                VulkanNative.DestroyInstance(instance, null);
                return Finish(dir, sb, 1);
            }
            SurfaceFormatKHR sel = default;
            bool fmtFound = false;
            foreach (var f in formats) if (f.Format == Format.B8G8R8A8Unorm) { sel = f; fmtFound = true; break; }
            if (!fmtFound) foreach (var f in formats) if (f.Format == Format.R8G8B8A8Unorm) { sel = f; fmtFound = true; break; }
            if (!fmtFound) { sel = formats[0]; }

            Extent2D extent = cap.CurrentExtent.Width != uint.MaxValue
                ? cap.CurrentExtent
                : new Extent2D(Math.Clamp(200u, cap.MinImageExtent.Width, cap.MaxImageExtent.Width),
                    Math.Clamp(200u, cap.MinImageExtent.Height, cap.MaxImageExtent.Height));
            uint minImages = Math.Max(2u, cap.MinImageCount);
            if (cap.MaxImageCount > 0 && minImages > cap.MaxImageCount) minImages = cap.MaxImageCount;

            float priority = 1.0f;
            var qci = new DeviceQueueCreateInfo
            {
                SType = StructureType.DeviceQueueCreateInfo,
                QueueFamilyIndex = qFamily,
                QueueCount = 1,
                PQueuePriorities = &priority,
            };
            string[] devExts = ["VK_KHR_swapchain"];
            nint devExtPtr = VulkanNative.StringArrayToPtr(devExts);
            var dci = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                QueueCreateInfoCount = 1,
                PQueueCreateInfos = &qci,
                EnabledExtensionCount = (uint)devExts.Length,
                PpEnabledExtensionNames = (byte**)devExtPtr,
            };
            Device device = default;
            r = VulkanNative.CreateDevice(chosen, ref dci, null, out device);
            VulkanNative.FreeStringArrayPtr(devExtPtr);
            sb.AppendLine($"vkCreateDevice: {r}");
            if (r != Result.Success)
            {
                VulkanNative.DestroySurfaceKHR(instance, surface, null);
                VulkanNative.DestroyInstance(instance, null);
                return Finish(dir, sb, 1);
            }
            VulkanNative.InitDevice(device);
            VulkanNative.GetDeviceQueue(device, qFamily, 0, out Queue queue);

            var swapInfo = new SwapchainCreateInfoKHR
            {
                SType = StructureType.SwapchainCreateInfoKhr,
                Surface = surface,
                MinImageCount = minImages,
                ImageFormat = sel.Format,
                ImageColorSpace = sel.ColorSpace,
                ImageExtent = extent,
                ImageArrayLayers = 1,
                ImageUsage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit,
                ImageSharingMode = SharingMode.Exclusive,
                PreTransform = cap.CurrentTransform,
                CompositeAlpha = SelectCompositeAlpha(cap.SupportedCompositeAlpha),
                PresentMode = PresentModeKHR.FifoKhr,
                Clipped = true,
            };
            r = VulkanNative.CreateSwapchainKHR(device, ref swapInfo, null, out SwapchainKHR swapchain);
            sb.AppendLine($"vkCreateSwapchainKHR: {r} extent={extent.Width}x{extent.Height} format={sel.Format} minImages={minImages}");
            if (r != Result.Success)
            {
                VulkanNative.DestroyDevice(device, null);
                VulkanNative.DestroySurfaceKHR(instance, surface, null);
                VulkanNative.DestroyInstance(instance, null);
                return Finish(dir, sb, 1);
            }

            uint imgCount = 0;
            VulkanNative.GetSwapchainImagesKHR(device, swapchain, ref imgCount, (Image*)null);
            var images = new Image[imgCount];
            VulkanNative.GetSwapchainImagesKHR(device, swapchain, ref imgCount, images);
            sb.AppendLine($"swapchain images: {imgCount}");
            r = ClearAndPresent(device, queue, qFamily, swapchain, images, sb);
            VulkanNative.DestroySwapchainKHR(device, swapchain, null);
            VulkanNative.DestroyDevice(device, null);
            VulkanNative.DestroySurfaceKHR(instance, surface, null);
            VulkanNative.DestroyInstance(instance, null);
            sb.AppendLine(r == Result.Success ? "SURFACE PROBE PASS" : "SURFACE PROBE FAIL");
            return Finish(dir, sb, r == Result.Success ? 0 : 1);
        }
        catch (Exception ex)
        {
            sb.AppendLine($"exception: {ex.GetType().Name}: {ex.Message}");
            if (!string.IsNullOrEmpty(dir))
            {
                try { return Finish(dir, sb, 2); } catch (Exception) { }
            }
            return -2;
        }
    }

    private static CompositeAlphaFlagsKHR SelectCompositeAlpha(CompositeAlphaFlagsKHR supported)
    {
        if ((supported & CompositeAlphaFlagsKHR.OpaqueBitKhr) != 0) return CompositeAlphaFlagsKHR.OpaqueBitKhr;
        if ((supported & CompositeAlphaFlagsKHR.InheritBitKhr) != 0) return CompositeAlphaFlagsKHR.InheritBitKhr;
        if ((supported & CompositeAlphaFlagsKHR.PreMultipliedBitKhr) != 0) return CompositeAlphaFlagsKHR.PreMultipliedBitKhr;
        if ((supported & CompositeAlphaFlagsKHR.PostMultipliedBitKhr) != 0) return CompositeAlphaFlagsKHR.PostMultipliedBitKhr;
        return CompositeAlphaFlagsKHR.OpaqueBitKhr;
    }

    private static int Finish(string dir, StringBuilder sb, int code)
    {
        string text = sb.ToString();
        Console.WriteLine(text);
        File.WriteAllText(Path.Combine(dir, "vulkan-surface-report.txt"), text);
        return code;
    }
}
