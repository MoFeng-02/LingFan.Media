namespace LingFan.Media.Platforms.OpenHarmony;

/// <summary>
/// OpenHarmony 平台服务。
/// </summary>
/// <remarks>
/// <para>实际 OHOS 硬解由 OpenHarmony 后端（AVCodec）提供，不经本接口；
/// <see cref="SupportsHardwareDecode"/> 为 true 表示该后端路径可用。</para>
/// <para><b>平台身份</b>：NativeAOT 交叉产物 RID 是 linux-musl-*，OS 自动探测无法识别 OHOS；
/// 本服务由宿主显式注册（不依赖 <c>PlatformDetector</c>），Platform 自报 OpenHarmony。</para>
/// <para><b>异步策略</b>：全部同步——属性为纯读取，仅查询能力，无 I/O。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class OpenHarmonyPlatformServices : IPlatformServices
{
    /// <inheritdoc/>
    public OSPlatform Platform => OSPlatform.Create("OpenHarmony");

    /// <inheritdoc/>
    public bool SupportsHardwareDecode => true;

    /// <inheritdoc/>
    public bool SupportsGPUInterop => false;

}
