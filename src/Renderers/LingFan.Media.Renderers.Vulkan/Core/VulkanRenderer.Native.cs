using System.Diagnostics;
using LingFan.Media.GPUShare.Vulkan;

namespace LingFan.Media.Renderers.Vulkan;

// VulkanRenderer 的 Win32 P/Invoke 段（模块句柄解析），部分类，由 VulkanRenderer.cs 按职责拆分，编译期等价。
internal sealed unsafe partial class VulkanRenderer
{

    // 内部辅助方法

    // 获取进程模块句柄供 Win32SurfaceCreateInfoKHR.Hinstance 使用。
    // LibraryImport P/Invoke，NativeAOT 兼容（源生成 marshaller，直接 P/Invoke，无运行时反射式封送）。
    [System.Runtime.InteropServices.LibraryImport("kernel32")]
    private static partial nint GetModuleHandleW(nint lpModuleName);
}
