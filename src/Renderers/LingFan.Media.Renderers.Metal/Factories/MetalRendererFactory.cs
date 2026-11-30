using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// <see cref="IVideoRendererFactory"/> 的 Metal 实现（macOS / iOS 上屏后端）。
/// </summary>
/// <remarks>
/// <para>DI 生命周期：Singleton 工厂。<see cref="Create"/> 返回 <see cref="MetalRenderer"/> 实例。</para>
/// <para><b>零拷贝分工</b>：本工厂只负责上屏渲染器；IOSurface 零拷贝生产者与设备上下文由
/// AddMetalRenderer 注册的 <c>MetalGpuFrameProducer</c>（Singleton，双契约 IGpuFrameProducer + IGpuDeviceContext）
/// 独立承担——解码后端经中立桥导入 IOSurface，产出的 GPU 纹理帧由本工厂创建的渲染器直接采样。</para>
/// <para>宽高比缩放：<see cref="ScaleMode"/>（契约层 <see cref="AspectRatioMode"/>）下传创建的渲染器，默认 <see cref="AspectRatioMode.Uniform"/>（信箱）。</para>
/// <para>AOT 兼容：sealed 类，无反射。</para>
/// </remarks>
public sealed class MetalRendererFactory : IVideoRendererFactory
{
    private readonly ILogger<MetalRenderer> _logger;

    /// <summary>软帧缩放模式（契约层 <see cref="AspectRatioMode"/>）。默认 <see cref="AspectRatioMode.Uniform"/>（保持比例，留黑边）。</summary>
    public AspectRatioMode ScaleMode { get; set; } = AspectRatioMode.Uniform;

    /// <summary>初始化 <see cref="MetalRendererFactory"/> 的新实例。</summary>
    public MetalRendererFactory(ILogger<MetalRenderer> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public IVideoRenderer Create()
    {
        return new MetalRenderer(_logger) { ScaleMode = this.ScaleMode };
    }
}
