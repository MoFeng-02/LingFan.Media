using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace LingFan.Media.Platforms;

/// <summary>
/// 运行时平台检测器。
/// </summary>
/// <remarks>
/// <para>使用 <see cref="OperatingSystem"/> 静态方法检测当前运行平台，
/// 供后端、渲染器、输出等模块按平台选择实现；Android、iOS、Mac Catalyst、Browser 与 OpenHarmony
/// 是独立的平台值，不并入 Linux、iOS 或 OSX。各 <c>IsXxx</c> 属性与 <see cref="Detect"/> 互斥。</para>
/// <para><b>OpenHarmony</b>：NativeAOT 交叉产物的 RID 是 <c>linux-musl-*</c>，
/// <see cref="OperatingSystem.IsLinux"/> 在 OHOS 上也为 true。<see cref="IsOpenHarmony"/> 优先读取
/// 应用配置开关 <c>LingFan.Media.Platforms.IsOpenHarmony</c>；未配置时仅在 Linux 上、
/// 且非 Android 时，依次探测 OHOS NDK 标志库的导出符号（任一命中即为 OHOS），
/// 首次访问探测一次并缓存；探测失败一律视为非 OHOS，不抛异常。
/// HarmonyOS NEXT 与 OpenHarmony 共用这套 NDK，均识别为 OpenHarmony。</para>
/// <para><b>裁剪</b>：直接调用 <see cref="OperatingSystem"/> 的判断在各 RID 下是常量，可被 ILLink / ILC 折叠，
/// 不可达的平台后端随之裁掉。<see cref="IsOpenHarmony"/>、<see cref="IsLinux"/>（Linux RID 上）、
/// <see cref="Detect"/> 与 <see cref="Current"/> 依赖运行时探测，默认不会被折叠。
/// 发布 OHOS 或普通 Linux 产物时，可在应用工程里设置上述开关为 <c>true</c> / <c>false</c>，
/// 让 <see cref="IsOpenHarmony"/> 成为裁剪期常量。</para>
/// <para><b>异步策略</b>：全部同步——属性为内存查询，首次访问的原生库探测只做一次加载，无 I/O 可 await。</para>
/// <para>AOT 兼容：static 类，无反射；原生库经 <see cref="NativeLibrary"/> 运行时解析。</para>
/// </remarks>
public static class PlatformDetector
{
    /// <summary>OpenHarmony 应用配置开关名；同时用于 <c>RuntimeHostConfigurationOption</c> 与 <see cref="AppContext"/>。</summary>
    private const string OpenHarmonySwitchName = "LingFan.Media.Platforms.IsOpenHarmony";

    // 以下 OSPlatform 值缓存为静态字段，避免每次 Detect 重复创建。
    private static readonly OSPlatform s_android = OSPlatform.Create("Android");
    private static readonly OSPlatform s_macCatalyst = OSPlatform.Create("MacCatalyst");
    private static readonly OSPlatform s_ios = OSPlatform.Create("iOS");
    private static readonly OSPlatform s_browser = OSPlatform.Create("Browser");
    private static readonly OSPlatform s_openHarmony = OSPlatform.Create("OpenHarmony");
    private static readonly OSPlatform s_unknown = OSPlatform.Create("Unknown");

    /// <summary>OHOS 标志库及其导出符号；任一可解析即判定为 OHOS。</summary>
    private static readonly (string Library, string Export)[] s_openHarmonyMarkers =
    [
        ("libnative_media_core.so", "OH_AVFormat_Create"),
        ("libhilog_ndk.z.so", "OH_LOG_Print"),
    ];

    /// <summary>OHOS 探测结果缓存；只在未配置开关且首次访问 <see cref="IsOpenHarmony"/> 时才会执行探测。</summary>
    /// <remarks>
    /// 不使用静态构造函数：否则在 Linux 上访问任意属性（如 <see cref="IsWindows"/>）都会提前触发探测。
    /// </remarks>
    private static readonly Lazy<bool> s_openHarmonyProbe =
        new(ProbeOpenHarmony, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>当前平台缓存，由 <see cref="DetectCore"/> 首次访问时计算。</summary>
    private static readonly Lazy<OSPlatform> s_current =
        new(DetectCore, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// 检测当前运行平台（结果缓存）。
    /// </summary>
    /// <returns>当前平台的 <see cref="OSPlatform"/> 值；无法识别时为 <c>Unknown</c>。</returns>
    /// <remarks>返回运行时值，对其做 <c>switch</c> 不会触发裁剪折叠；需要裁剪时请直接用 <c>IsXxx</c>。</remarks>
    public static OSPlatform Detect() => s_current.Value;

    /// <summary>当前平台，等同于 <see cref="Detect"/>。</summary>
    public static OSPlatform Current => s_current.Value;

    /// <summary>当前是否为 Windows 平台。</summary>
    public static bool IsWindows => OperatingSystem.IsWindows();

    /// <summary>当前是否为 Linux 平台；已排除同样报告 Linux 的 OpenHarmony，以及 Android。</summary>
    /// <remarks>非 Linux RID 上第一个操作数为常量 false，整个表达式可被折叠；Linux RID 上仍取决于 <see cref="IsOpenHarmony"/>。</remarks>
    public static bool IsLinux =>
        OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid() && !IsOpenHarmony;

    /// <summary>当前是否为 macOS 平台；已排除 Mac Catalyst。</summary>
    public static bool IsMacOS => OperatingSystem.IsMacOS() && !OperatingSystem.IsMacCatalyst();

    /// <summary>当前是否为 Android 平台。</summary>
    public static bool IsAndroid => OperatingSystem.IsAndroid();

    /// <summary>当前是否为 iOS 平台；已排除 Mac Catalyst。</summary>
    public static bool IsIOS => OperatingSystem.IsIOS() && !OperatingSystem.IsMacCatalyst();

    /// <summary>当前是否为 Mac Catalyst 平台。</summary>
    public static bool IsMacCatalyst => OperatingSystem.IsMacCatalyst();

    /// <summary>当前是否为浏览器（WebAssembly）平台。</summary>
    public static bool IsBrowser => OperatingSystem.IsBrowser();

    /// <summary>当前是否为 OpenHarmony / HarmonyOS NEXT 运行时。</summary>
    /// <remarks>
    /// <para>判定顺序：先读应用配置开关 <c>LingFan.Media.Platforms.IsOpenHarmony</c>，已配置则直接采用；
    /// 未配置时回退到运行时探测，首次访问探测一次并缓存。非 Linux 系平台不加载任何原生库，不抛异常。</para>
    /// <para>开关由应用工程通过 <c>RuntimeHostConfigurationOption</c>（<c>Trim="true"</c>）设置。
    /// 已配置时裁剪器把本属性替换为常量，探测代码与对应平台后端一并裁掉；
    /// 属性体内自行读取开关，保证未裁剪运行时与裁剪后行为一致。</para>
    /// <para>本属性以 <see cref="FeatureSwitchDefinitionAttribute"/> 标记为功能开关的定义点，供 ILLink / ILC 在裁剪期替换。</para>
    /// </remarks>
    [FeatureSwitchDefinition(OpenHarmonySwitchName)]
    public static bool IsOpenHarmony =>
        AppContext.TryGetSwitch(OpenHarmonySwitchName, out bool configured)
            ? configured
            : s_openHarmonyProbe.Value;

    /// <summary>
    /// 计算当前平台。
    /// </summary>
    /// <remarks>顺序有意义：Android、Mac Catalyst 先于 Linux、iOS、macOS 判断；OHOS 必须在 Linux 之前。</remarks>
    private static OSPlatform DetectCore()
    {
        if (OperatingSystem.IsWindows()) return OSPlatform.Windows;
        if (OperatingSystem.IsAndroid()) return s_android;
        if (OperatingSystem.IsMacCatalyst()) return s_macCatalyst;
        if (OperatingSystem.IsIOS()) return s_ios;
        if (OperatingSystem.IsBrowser()) return s_browser;
        if (OperatingSystem.IsMacOS()) return OSPlatform.OSX;
        if (IsOpenHarmony) return s_openHarmony;   // 必须在 Linux 之前：OHOS 的 IsLinux() 也为 true
        if (OperatingSystem.IsLinux()) return OSPlatform.Linux;
        return s_unknown;
    }

    /// <summary>
    /// 探测当前是否为 OpenHarmony。
    /// </summary>
    /// <returns>任一标志库的导出符号可解析时为 <c>true</c>；非 Linux、Android 或探测失败时为 <c>false</c>。</returns>
    private static bool ProbeOpenHarmony()
    {
        // OHOS 的 IsLinux() 为 true；其他平台没必要探测（Browser 上 NativeLibrary 还可能抛 PlatformNotSupported）。
        if (!OperatingSystem.IsLinux() || OperatingSystem.IsAndroid()) return false;

        foreach (var (library, export) in s_openHarmonyMarkers)
        {
            if (ProbeMarker(library, export)) return true;
        }
        return false;
    }

    /// <summary>
    /// 探测单个标志库及其导出符号。
    /// </summary>
    /// <param name="library">原生库文件名。</param>
    /// <param name="export">库内应存在的导出符号名。</param>
    /// <returns>库可加载且符号可解析时为 <c>true</c>；任何失败均为 <c>false</c>。</returns>
    /// <remarks>探测后立即释放句柄；探测方法承诺不抛异常，加载与释放中的任何异常都不外传。</remarks>
    private static bool ProbeMarker(string library, string export)
    {
        nint handle = nint.Zero;

        try
        {
            // TryLoad 失败时 handle 为 0，finally 中不会释放。
            if (!NativeLibrary.TryLoad(library, out handle))
                return false;

            return NativeLibrary.TryGetExport(handle, export, out _);
        }
        catch (Exception)
        {
            // 任何失败都等价于"不是 OHOS"。
            return false;
        }
        finally
        {
            if (handle != nint.Zero)
            {
                try
                {
                    NativeLibrary.Free(handle);
                }
                catch (Exception)
                {
                    // 释放异常不改变已经取得的探测结果。
                }
            }
        }
    }
}
