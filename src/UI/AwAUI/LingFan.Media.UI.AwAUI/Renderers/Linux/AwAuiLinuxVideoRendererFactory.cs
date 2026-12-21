using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.Vulkan;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 创建 <see cref="AwAuiLinuxVideoRenderer"/> 的工厂。
/// </summary>
/// <remarks>
/// 每次 <see cref="Create"/> 返回独立实例。共享表面工厂使用三槽轮换，
/// 供 UI 在设备空闲交接并切换无回调快照后无竞争地重绘当前共享图像。
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class AwAuiLinuxVideoRendererFactory : IVideoRendererFactory
{
    private readonly ILoggerFactory _loggerFactory;
    private readonly VulkanRendererFactory? _vulkanFactory;

    /// <summary>初始化 <see cref="AwAuiLinuxVideoRendererFactory"/> 的新实例。</summary>
    /// <param name="loggerFactory">日志工厂。</param>
    /// <param name="vulkanFactory">LingFan 的 Vulkan 渲染器工厂；宿主未注册 Vulkan 渲染器时为 null（仅软件位图可用）。</param>
    public AwAuiLinuxVideoRendererFactory(ILoggerFactory loggerFactory, VulkanRendererFactory? vulkanFactory = null)
    {
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _vulkanFactory = vulkanFactory;
    }

    /// <inheritdoc/>
    public IVideoRenderer Create()
    {
        ISharedGpuSurfaceSourceFactory? shared = _vulkanFactory is null
            ? null
            : new VulkanSharedSurfaceSourceFactory(_vulkanFactory, _loggerFactory, slotCountOverride: 3, disableSemaphoreSync: true);
        return new AwAuiLinuxVideoRenderer(shared, _loggerFactory.CreateLogger<AwAuiLinuxVideoRenderer>());
    }
}
