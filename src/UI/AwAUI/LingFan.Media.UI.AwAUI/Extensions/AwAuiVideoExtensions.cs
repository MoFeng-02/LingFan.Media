using LingFan.Media.Abstractions;
using LingFan.Media.Composition;
using LingFan.Media.Renderers.Vulkan;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// AwAUI 宿主的媒体服务注册扩展。
/// </summary>
/// <remarks>
/// <para>AwAUI 适配不创建独立的 Tools 侧渲染逻辑：宿主只通过 <c>MediaBuilder</c> 接上服务，
/// 帧呈现与视口驱动都由 <see cref="VideoView"/> 和 <see cref="IAwAuiVideoRenderer"/> 完成。</para>
/// </remarks>
public static class AwAuiVideoExtensions
{
    /// <summary>
    /// 注册 AwAUI 视频渲染器工厂（<see cref="IVideoRendererFactory"/> 单例）。
    /// </summary>
    /// <param name="builder">媒体服务构建器。</param>
    /// <returns>同一个 <paramref name="builder"/>，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> 为 null。</exception>
    /// <remarks>
    /// <para><b>平台选择</b>：Windows 注册 D3D11 硬件帧零拷贝 + CPU 位图回退渲染器；macOS / iOS 注册 Metal
    /// 硬件帧 → BGRA8 IOSurface 零拷贝 + CPU 位图回退渲染器。这两类平台须先调用对应的
    /// <c>AddD3D11Renderer()</c> 或 <c>AddMetalRenderer()</c> 提供共享 <see cref="IGpuDeviceContext"/>。
    /// Android 注册 MediaCodec 硬件帧 → AwAUI GLES <c>HardwareBuffer</c> 导入 + CPU 位图回退渲染器，
    /// 硬件帧须解码后端开启 <c>EnableHardwareZeroCopy</c>，并需要 AwAUI GPU 渲染后端。
    /// Linux 注册 VAAPI→Vulkan 共享表面零拷贝 + CPU 位图回退渲染器，需要宿主先调用 <c>AddVulkanRenderer()</c>
    /// 提供共享 Vulkan 设备，并让 AwAUI 使用 Vulkan 后端。
    /// 其它平台注册跨平台 CPU 位图渲染器 <see cref="AwAuiVideoPresenter"/>（NV12 软件帧），不需要 GPU 设备。</para>
    /// <para><b>调用顺序</b>：应把本方法放在其它视频渲染器工厂之后。播放器与 <see cref="VideoView"/>
    /// 都解析最后注册的 <see cref="IVideoRendererFactory"/>，因此该通道成为默认视频管线并负责 AwAUI 上屏。</para>
    /// <para><b>异步策略</b>：同步配置——纯 DI 注册，无 I/O。</para>
    /// </remarks>
    public static MediaBuilder AddAwAuiVideoRenderer(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddSingleton<IVideoRendererFactory>(sp =>
        {
            if (OperatingSystem.IsWindows())
            {
                return new AwAuiWindowsVideoRendererFactory(
                    sp.GetService<IGpuDeviceContext>(),
                    sp.GetRequiredService<ILoggerFactory>());
            }

            if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS())
            {
                return new AwAuiAppleVideoRendererFactory(
                    sp.GetService<IGpuDeviceContext>(),
                    sp.GetRequiredService<ILoggerFactory>());
            }

            if (OperatingSystem.IsAndroid())
            {
                return new AwAuiAndroidVideoRendererFactory(
                    sp.GetRequiredService<ILoggerFactory>());
            }

            if (OperatingSystem.IsLinux())
            {
                return new AwAuiLinuxVideoRendererFactory(
                    sp.GetRequiredService<ILoggerFactory>(),
                    sp.GetService<VulkanRendererFactory>());
            }

            return new AwAuiVideoPresenterFactory();
        });
        return builder;
    }
}
