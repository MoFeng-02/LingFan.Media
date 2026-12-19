using LingFan.Media.Platforms;

namespace LingFan.Media.Backends.OpenHarmony;

/// <summary>
/// OpenHarmony 运行时探测。NativeAOT 交叉产物的 RID 是 linux-musl-*，
/// <see cref="OperatingSystem.IsLinux"/> 在 OHOS 上也为 true，不能用作平台判据；
/// 以 OHOS 媒体基础库（libnative_media_core.so）的导出符号是否可解析为准
/// （桌面 Linux/Windows/macOS 不存在该库）。未配置应用开关时，探测由
/// <see cref="PlatformDetector.IsOpenHarmony"/> 首次访问时执行一次并缓存，本类型复用其结果。
/// </summary>
/// <remarks>
/// <para>解析失败即判非 OHOS，不抛异常。</para>
/// </remarks>
internal static class OpenHarmonyRuntime
{
    /// <summary>当前运行时是否为 OpenHarmony（含 HarmonyOS NEXT）。</summary>
    public static bool IsOpenHarmony => PlatformDetector.IsOpenHarmony;

    /// <summary>要求当前运行时为 OpenHarmony，否则抛出。</summary>
    /// <exception cref="PlatformNotSupportedException">非 OpenHarmony 运行时。</exception>
    public static void EnsureOpenHarmony()
    {
        if (!IsOpenHarmony)
            throw new PlatformNotSupportedException(
                "OpenHarmony 后端仅支持 OpenHarmony/HarmonyOS 运行时。其他平台请使用对应平台后端。");
    }
}
