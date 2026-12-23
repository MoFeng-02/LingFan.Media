namespace LingFan.Media.Platforms.IOS;

/// <summary>
/// iOS 平台服务。
/// </summary>
/// <remarks>
/// <para>桩——<see cref="CreateHardwareDecoder"/> 和 <see cref="GetGPUContext"/> 抛出 <see cref="NotSupportedException"/>。
/// 实际 iOS 硬解由 Apple 后端提供（VideoToolbox），GPU 互操作由 Apple 后端经 IOSurface 交付、Metal 渲染器导入为 MTLTexture，均不经本接口。</para>
/// <para><b>能力属性</b>：<see cref="SupportsHardwareDecode"/> 与 <see cref="SupportsGPUInterop"/> 为 true，表示上述已接入的 VideoToolbox 解码与 IOSurface -> Metal 路径。
/// 零拷贝由 Apple 后端选项 <c>EnableVideoToolboxZeroCopy</c> 控制且默认开启；Metal 生产者缺失、预检未过或单帧导入失败时回落 CPU 软拷贝。
/// 能力属性声明平台路径，模拟器等环境没有硬件解码器时会话仍回落到软件解码。</para>
/// <para><b>GPU 零拷贝路径</b>：
/// VideoToolbox -> CVPixelBuffer -> IOSurface -> MTLTexture -> MetalRenderer -> CAMetalLayer -> Display</para>
/// <para><b>异步策略</b>：全部同步——属性为纯读取，方法为桩抛异常，无 I/O。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class IOSPlatformServices : IPlatformServices
{
    /// <inheritdoc/>
    public OSPlatform Platform => OSPlatform.Create("iOS");

    /// <inheritdoc/>
    /// <remarks>iOS 硬解由 Apple 后端（VideoToolbox）提供，该路径已接入，故报 true；
    /// 逐会话是否实际硬解以解码器的 <see cref="IVideoDecoder.IsHardwareAccelerated"/> 为准。</remarks>
    public bool SupportsHardwareDecode => true;

    /// <inheritdoc/>
    /// <remarks>Apple 后端经 IOSurface 交付解码帧、Metal 渲染器零拷贝导入，该互操作路径已接入，故报 true；
    /// 是否启用取决于零拷贝选项与 Metal 生产者，不可用时回落 CPU 软拷贝。</remarks>
    public bool SupportsGPUInterop => true;

    /// <inheritdoc/>
    public IVideoDecoder? CreateHardwareDecoder(VideoCodec codec)
        => throw new NotSupportedException(
            "iOS 硬件解码未经本工厂接缝实现；实际 VideoToolbox 硬解路径由 Apple 后端提供。");

    /// <inheritdoc/>
    public object? GetGPUContext(GPUApiType type)
        => throw new NotSupportedException(
            "iOS GPU 上下文未经本工厂接缝实现。");
}
