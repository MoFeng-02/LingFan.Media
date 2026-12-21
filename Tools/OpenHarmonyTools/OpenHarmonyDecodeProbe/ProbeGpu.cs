using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.GPUShare.Vulkan;
using Silk.NET.Vulkan;

namespace LingFan.Media.OpenHarmonyDecodeProbe;

/// <summary>
/// GPU / Vulkan 能力探测导出：确认 OpenHarmony 运行时能否加载 Vulkan loader，
/// 列出实例扩展、物理设备与设备扩展（重点看 VK_OHOS_surface / VK_OHOS_native_buffer /
/// VK_OHOS_external_memory）。报告写 dir/gpu-report.txt。
/// </summary>
public static unsafe class ProbeGpu
{
    /// <summary>探测 Vulkan 可用性并写报告。</summary>
    /// <param name="dirPtr">输出目录（UTF-8；沙箱 files 目录）。</param>
    /// <returns>0=已写出报告；-1=目录为空；-2=异常。</returns>
    [UnmanagedCallersOnly(EntryPoint = "probe_gpu_probe")]
    public static int GpuProbe(nint dirPtr)
    {
        try
        {
            string? dir = Marshal.PtrToStringUTF8(dirPtr);
            if (string.IsNullOrEmpty(dir)) return -1;
            var sb = new StringBuilder();
            sb.AppendLine("=== OpenHarmony GPU/Vulkan capability dump ===");
            sb.AppendLine($"time={DateTime.Now:yyyy-MM-dd HH:mm:ss}");

            string[] libs = ["libvulkan.so.1", "libvulkan.so", "libvulkan_ohos.so", "libnative_buffer.so",
                "libnative_image.so", "libnative_window.so", "libnative_media_vdec.so", "libnative_media_codecbase.so"];
            foreach (string lib in libs)
            {
                bool ok = NativeLibrary.TryLoad(lib, out nint h);
                sb.AppendLine($"load {lib}: {(ok ? "OK" : "FAIL")}");
                if (ok) NativeLibrary.Free(h);
            }

            try
            {
                VulkanNative.InitBootstrap();
                string[] exts = VulkanNative.EnumerateInstanceExtensionNames();
                sb.AppendLine($"instance extensions ({exts.Length}): {string.Join(", ", exts)}");

                var appInfo = new ApplicationInfo
                {
                    SType = StructureType.ApplicationInfo,
                    ApiVersion = (uint)((1 << 22) | (3 << 12)),
                };
                // VK_KHR_surface 必须启用，VulkanNative.InitInstance 会解析 surface 能力函数并断言非空；
                // VK_OHOS_surface 是 OpenHarmony 平台表面创建扩展（vkCreateSurfaceOHOS）。
                string[] wanted = ["VK_KHR_surface", "VK_OHOS_surface"];
                string[] enabled = [.. exts.Intersect(wanted)];
                sb.AppendLine($"enabling instance extensions: {string.Join(", ", enabled)}");
                nint extPtr = VulkanNative.StringArrayToPtr(enabled);
                var instInfo = new InstanceCreateInfo
                {
                    SType = StructureType.InstanceCreateInfo,
                    PApplicationInfo = &appInfo,
                    EnabledExtensionCount = (uint)enabled.Length,
                    PpEnabledExtensionNames = (byte**)extPtr,
                };
                Result r;
                Instance instance = default;
                try
                {
                    r = VulkanNative.CreateInstance(ref instInfo, null, out instance);
                }
                finally
                {
                    VulkanNative.FreeStringArrayPtr(extPtr);
                }
                sb.AppendLine($"vkCreateInstance: {r}");
                if (r == Result.Success)
                {
                    VulkanNative.InitInstance(instance);
                    uint count = 0;
                    Result er = VulkanNative.EnumeratePhysicalDevices(instance, ref count, null);
                    sb.AppendLine($"EnumeratePhysicalDevices: result={er} count={count}");
                    if (count > 0)
                    {
                        var devices = new PhysicalDevice[count];
                        fixed (PhysicalDevice* p = devices)
                        {
                            er = VulkanNative.EnumeratePhysicalDevices(instance, ref count, p);
                            sb.AppendLine($"EnumeratePhysicalDevices(list): result={er} count={count}");
                        }
                        for (int i = 0; i < count; i++)
                        {
                            PhysicalDeviceProperties props;
                            VulkanNative.GetPhysicalDeviceProperties(devices[i], &props);
                            byte* namePtr = props.DeviceName;
                            string name = ReadFixed(namePtr, 256);
                            sb.AppendLine($"device[{i}]: name={name} type={props.DeviceType} apiVersion={props.ApiVersion >> 22}.{(props.ApiVersion >> 12) & 0x3FF}.{props.ApiVersion & 0xFFF} vendor=0x{props.VendorID:X4} device=0x{props.DeviceID:X4} driver=0x{props.DriverVersion:X}");

                            uint extCount = 0;
                            Result dr = VulkanNative.EnumerateDeviceExtensionProperties(devices[i], null, ref extCount, null);
                            sb.AppendLine($"  device extensions: result={dr} count={extCount}");
                            if (extCount > 0)
                            {
                                var propsArr = new ExtensionProperties[extCount];
                                fixed (ExtensionProperties* ep = propsArr)
                                {
                                    dr = VulkanNative.EnumerateDeviceExtensionProperties(devices[i], null, ref extCount, ep);
                                }
                                var names = new List<string>();
                                for (int j = 0; j < extCount; j++)
                                {
                                    string extName;
                                    fixed (byte* extNamePtr = propsArr[j].ExtensionName)
                                        extName = ReadFixed(extNamePtr, 256);
                                    names.Add(extName);
                                }
                                sb.AppendLine("  extensions: " + string.Join(", ", names));
                            }

                            uint qCount = 0;
                            VulkanNative.GetPhysicalDeviceQueueFamilyProperties(devices[i], ref qCount, null);
                            var qProps = new QueueFamilyProperties[qCount];
                            fixed (QueueFamilyProperties* qp = qProps)
                            {
                                VulkanNative.GetPhysicalDeviceQueueFamilyProperties(devices[i], ref qCount, qp);
                            }
                            for (int q = 0; q < qCount; q++)
                                sb.AppendLine($"  queueFamily[{q}]: flags={qProps[q].QueueFlags} count={qProps[q].QueueCount}");
                        }
                    }
                    VulkanNative.DestroyInstance(instance, null);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"vulkan probe exception: {ex.GetType().Name}: {ex.Message}");
            }

            string text = sb.ToString();
            Console.WriteLine(text);
            File.WriteAllText(Path.Combine(dir, "gpu-report.txt"), text);
            return 0;
        }
        catch (Exception)
        {
            return -2;
        }
    }

    private static string ReadFixed(byte* p, int max)
    {
        int len = 0;
        while (len < max && p[len] != 0) len++;
        return Encoding.UTF8.GetString(p, len);
    }
}
