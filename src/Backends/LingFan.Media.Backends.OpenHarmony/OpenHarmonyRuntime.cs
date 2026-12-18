namespace LingFan.Media.Backends.OpenHarmony;

/// <summary>
/// OpenHarmony 运行时探测。NativeAOT 交叉产物的 RID 是 linux-musl-*，
/// <see cref="OperatingSystem.IsLinux"/> 在 OHOS 上也为 true，不能用作平台判据；
/// 以 OHOS 媒体基础库（libnative_media_core.so）的导出符号是否可解析为准
/// （桌面 Linux/Windows/macOS 不存在该库）。
/// </summary>
/// <remarks>
/// <para>探测只在首次访问时执行一次并缓存（静态字段初始化，线程安全）；
/// 解析失败即判非 OHOS，不抛异常。</para>
/// <para>NativeLibrary 是运行时解析，非编译期绑定，不受裁剪器影响；AOT 安全。</para>
/// </remarks>
internal static class OpenHarmonyRuntime
{
    private static readonly bool s_isOpenHarmony = Probe();

    /// <summary>当前运行时是否为 OpenHarmony（含 HarmonyOS NEXT）。</summary>
    public static bool IsOpenHarmony => s_isOpenHarmony;

    /// <summary>要求当前运行时为 OpenHarmony，否则抛出。</summary>
    /// <exception cref="PlatformNotSupportedException">非 OpenHarmony 运行时。</exception>
    public static void EnsureOpenHarmony()
    {
        if (!s_isOpenHarmony)
            throw new PlatformNotSupportedException(
                "OpenHarmony 后端仅支持 OpenHarmony/HarmonyOS 运行时。其他平台请使用对应平台后端。");
    }

    private static bool Probe()
    {
        // 判据库选媒体基础库：OHOS 系统必在（/system/lib64），且桌面 Linux 无此库。
        // 图形库（libnative_buffer 等）在部分模拟器镜像位于 platformsdk 命名空间，
        // 应用默认链接器命名空间不可见，不能用作探测判据。
        try
        {
            nint lib = NativeLibrary.Load(Interop.OhosLibraries.MediaCore);
            try
            {
                return NativeLibrary.TryGetExport(lib, "OH_AVFormat_Create", out _);
            }
            finally
            {
                NativeLibrary.Free(lib);
            }
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }
}