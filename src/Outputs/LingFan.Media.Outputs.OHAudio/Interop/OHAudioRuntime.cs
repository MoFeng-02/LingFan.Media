namespace LingFan.Media.Outputs.OHAudio;

/// <summary>
/// OpenHarmony 运行时探测：以 OHAudio 库（<c>libohaudio.so</c>）的导出符号是否可解析为准。
/// </summary>
/// <remarks>
/// <para>NativeAOT 交叉产物的 RID 是 linux-musl-*，<see cref="OperatingSystem.IsLinux"/> 无法区分
/// OHOS 与桌面 Linux，因此不用 OS 判定；桌面系统没有可解析 <c>OH_AudioStreamBuilder_Create</c> 的
/// <c>libohaudio.so</c>，探测即判非 OHOS。</para>
/// <para>探测只在首次访问时执行一次并缓存（静态字段初始化，线程安全）；解析失败即判否，不抛异常。</para>
/// <para>NativeLibrary 是运行时解析，不受裁剪器影响；AOT 安全。</para>
/// </remarks>
internal static class OHAudioRuntime
{
    private const string LibraryName = "libohaudio.so";
    private const string AnchorExport = "OH_AudioStreamBuilder_Create";

    private static readonly bool s_isOpenHarmony = Probe();

    /// <summary>当前运行时是否提供 OHAudio（OpenHarmony / HarmonyOS）。</summary>
    public static bool IsOpenHarmony => s_isOpenHarmony;

    /// <summary>要求当前运行时为 OpenHarmony，否则抛出。</summary>
    /// <exception cref="PlatformNotSupportedException">非 OpenHarmony 运行时。</exception>
    public static void EnsureOpenHarmony()
    {
        if (!s_isOpenHarmony)
            throw new PlatformNotSupportedException(
                "OHAudio 输出仅支持 OpenHarmony/HarmonyOS 运行时（需提供 libohaudio.so）。");
    }

    private static bool Probe()
    {
        try
        {
            if (!NativeLibrary.TryLoad(LibraryName, out IntPtr lib))
                return false;
            try
            {
                return NativeLibrary.TryGetExport(lib, AnchorExport, out _);
            }
            finally
            {
                NativeLibrary.Free(lib);
            }
        }
        catch
        {
            return false;
        }
    }
}
