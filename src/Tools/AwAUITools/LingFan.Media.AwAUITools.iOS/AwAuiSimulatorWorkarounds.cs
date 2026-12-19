using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LingFan.Media.Apple.Shared;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// x86_64 iOS 模拟器上的 AwAUI 0.2.26 兼容处理。
/// </summary>
/// <remarks>
/// <para>AwAUI 的 Metal 后端按 <c>hasUnifiedMemory</c> 选择外部纹理的存储模式：模拟器返回 false，
/// 于是选择了 iOS 不支持的 <c>MTLStorageModeManaged</c>，导入首个硬件帧时触发 Metal 断言。
/// 仅在该模拟器架构上把该查询置为 true，使 AwAUI 选用 <c>MTLStorageModeShared</c>。</para>
/// <para>另阻止 AwAUI 创建 Metal 二进制归档缓存：该缓存的异步序列化在同一模拟器上会触发原生断言。</para>
/// </remarks>
internal static unsafe partial class AwAuiSimulatorWorkarounds
{
    private static bool s_applied;

    /// <summary>在创建 AwAUI 渲染后端前应用兼容处理（仅 x86_64 iOS 模拟器生效）。</summary>
    internal static void Apply()
    {
        if (s_applied || !OperatingSystem.IsIOS() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return;
        s_applied = true;
        DisableBinaryArchive();
        ForceUnifiedMemory();
    }

    private static void DisableBinaryArchive()
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "awaui-metal-cache");
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            if (!File.Exists(path))
                File.WriteAllText(path, "disabled on x86_64 simulator");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AwAUITools] 无法禁用 AwAUI Metal 归档缓存：{ex.Message}");
        }
    }

    private static void ForceUnifiedMemory()
    {
        try
        {
            AppleRuntime.EnsureResolverRegistered(typeof(AwAuiSimulatorWorkarounds).Assembly);
            nint device = AppleRuntime.MTLCreateSystemDefaultDevice();
            if (device == nint.Zero)
                return;
            try
            {
                nint cls = object_getClass(device);
                nint selector = AppleRuntime.Sel("hasUnifiedMemory");
                nint method = class_getInstanceMethod(cls, selector);
                nint imp = (nint)(delegate* unmanaged[Cdecl]<nint, nint, byte>)&HasUnifiedMemoryOverride;
                if (method != nint.Zero)
                {
                    method_setImplementation(method, imp);
                }
                else
                {
                    byte[] types = "c@:"u8.ToArray();
                    fixed (byte* p = types)
                        class_addMethod(cls, selector, imp, (sbyte*)p);
                }
            }
            finally
            {
                AppleRuntime.objc_release(device);
            }
            Console.WriteLine("[AwAUITools] 已为 x86_64 iOS 模拟器启用 MTLStorageModeShared 兼容处理。");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[AwAUITools] 无法应用 Metal 存储模式兼容处理：{ex.Message}");
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static byte HasUnifiedMemoryOverride(nint self, nint selector) => 1;

    [LibraryImport("libobjc", EntryPoint = "object_getClass")]
    private static partial nint object_getClass(nint obj);

    [LibraryImport("libobjc", EntryPoint = "class_getInstanceMethod")]
    private static partial nint class_getInstanceMethod(nint cls, nint selector);

    [LibraryImport("libobjc", EntryPoint = "method_setImplementation")]
    private static partial nint method_setImplementation(nint method, nint imp);

    [LibraryImport("libobjc", EntryPoint = "class_addMethod")]
    private static partial byte class_addMethod(nint cls, nint selector, nint imp, sbyte* types);
}
