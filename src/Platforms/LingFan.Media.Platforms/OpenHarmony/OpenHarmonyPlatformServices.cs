namespace LingFan.Media.Platforms.OpenHarmony;

/// <summary>
/// OpenHarmony 平台服务（工厂接缝为桩）。
/// </summary>
/// <remarks>
/// <para>桩——<see cref="CreateHardwareDecoder"/> 和 <see cref="GetGPUContext"/> 抛出 <see cref="NotSupportedException"/>。
/// 实际 OHOS 硬解由 OpenHarmony 后端（AVCodec）提供，不经本接口；
/// <see cref="SupportsHardwareDecode"/> 为 true 表示该后端路径可用。</para>
/// <para><b>平台身份</b>：NativeAOT 交叉产物 RID 是 linux-musl-*，OS 自动探测无法识别 OHOS；
/// 本服务由宿主显式注册（不依赖 <c>PlatformDetector</c>），Platform 自报 OpenHarmony。</para>
/// <para><b>异步策略</b>：全部同步——属性为纯读取，方法为桩抛异常，无 I/O。</para>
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

    /// <inheritdoc/>
    public IVideoDecoder? CreateHardwareDecoder(VideoCodec codec)
        => throw new NotSupportedException(
            "OpenHarmony 硬件解码未经本工厂接缝实现；实际 AVCodec 硬解路径由 OpenHarmony 后端提供。");

    /// <inheritdoc/>
    public object? GetGPUContext(GPUApiType type)
        => throw new NotSupportedException(
            "OpenHarmony GPU 上下文未经本工厂接缝实现。");
}