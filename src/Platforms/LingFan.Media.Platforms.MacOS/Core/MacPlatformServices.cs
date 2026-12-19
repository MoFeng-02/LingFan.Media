namespace LingFan.Media.Platforms.MacOS;

/// <summary>
/// macOS 平台服务（工厂接缝为桩）。
/// </summary>
/// <remarks>
/// <para>桩——<see cref="CreateHardwareDecoder"/> 和 <see cref="GetGPUContext"/> 抛出 <see cref="NotSupportedException"/>。
/// 实际 macOS 硬解由 Apple 后端提供（VideoToolbox），不经本接口；IOSurface -> Metal 零拷贝路径尚未接线。</para>
/// <para><b>GPU 零拷贝路径</b>：
/// VideoToolbox -> CVPixelBuffer -> IOSurface -> MTLTexture -> MetalRenderer -> CAMetalLayer -> Display</para>
/// <para><b>异步策略</b>：全部同步——属性为纯读取，方法为桩抛异常，无 I/O。
/// 不声明 <c>async</c>：方法体无 <c>await</c>，加了也只是伪异步。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class MacPlatformServices : IPlatformServices
{
    /// <inheritdoc/>
    public OSPlatform Platform => OSPlatform.OSX;

    /// <inheritdoc/>
    /// <remarks>能力指本工厂接缝自身：macOS 硬解由 Apple 后端（VideoToolbox）提供，
    /// 本接缝未实现硬解工厂，自报 false（能力自报与行为一致，不假绿）。</remarks>
    public bool SupportsHardwareDecode => false;

    /// <inheritdoc/>
    /// <remarks>本接缝未实现 GPU 上下文工厂，自报 false；IOSurface 零拷贝由 Apple 后端与 Metal 渲染器承担。</remarks>
    public bool SupportsGPUInterop => false;

    /// <inheritdoc/>
    public IVideoDecoder? CreateHardwareDecoder(VideoCodec codec)
        => throw new NotSupportedException(
            "macOS 硬件解码未经本工厂接缝实现；实际 VideoToolbox 硬解路径由 Apple 后端提供。");

    /// <inheritdoc/>
    public object? GetGPUContext(GPUApiType type)
        => throw new NotSupportedException(
            "macOS GPU 上下文未经本工厂接缝实现。");
}
