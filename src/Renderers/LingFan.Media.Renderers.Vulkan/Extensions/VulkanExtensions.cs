using LingFan.Media.Renderers.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Vulkan;

/// <summary>
/// Vulkan 渲染器 DI 注册扩展方法。
/// </summary>
/// <remarks>
/// <para>使用模式：<code>services.AddLingFanMedia().AddVulkanRenderer()</code></para>
/// <para>注册 <see cref="VulkanRendererFactory"/> 为 Singleton。
/// 调用 <c>Create()</c> 返回缓存的 <see cref="VulkanRenderer"/> 单例（共享 GPU Device）。</para>
/// <para>同时注册 <see cref="IGpuDeviceContext"/>（由工厂持有的 <see cref="RenderContext"/> 实现），
/// 供 Avalonia / FFmpeg 硬解等层查询 GPU 能力（依赖倒置严守）。</para>
/// <para>此方法为同步配置（config 分类），无 I/O。</para>
/// </remarks>
public static class VulkanExtensions
{
    /// <summary>
    /// 注册 Vulkan 渲染器（跨平台 GPU 渲染：Windows / Linux / Android；macOS/iOS 经 MoltenVK 覆盖——
    /// 仅引入 MoltenVK 让 Vulkan 后端在 Apple 平台初始化/跑 SwapChain 的有头路径；无空域零拷贝上屏属第二类，待 Apple 合成栈落地）。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddVulkanRenderer(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // 零拷贝跨 GPU 对齐：按构建期硬解开关默认开启（EnableHardwareDecode 默认 true）。
        // 硬件解码开启时 D3D11VA 共享纹理存在，须对齐到其所在 GPU；关闭时回落「独显优先」启发式。
        bool alignToD3D11 = builder.Options.EnableHardwareDecode;
        builder.Services.AddSingleton<VulkanRendererFactory>(sp =>
        {
            var factory = new VulkanRendererFactory(sp.GetRequiredService<ILoggerFactory>());
            factory.AlignToD3D11DefaultAdapter = alignToD3D11;
            return factory;
        });
        builder.Services.AddSingleton<IVideoRendererFactory>(sp => sp.GetRequiredService<VulkanRendererFactory>());

        // 中立 GPU 设备上下文（Abstractions 契约），由 VulkanRendererFactory 注入能力。
        // RenderContext 实现 IGpuDeviceContext，Avalonia / Outputs 等层可查询 GPU 能力
        // 而无需引用具体渲染器模块（依赖倒置严守）。
        builder.Services.AddSingleton<IGpuDeviceContext>(sp =>
        {
            var factory = sp.GetRequiredService<VulkanRendererFactory>();
            return factory.Context;
        });

        // 中立 GPU 帧生产者桥（Abstractions 契约）：解码后端经此把原生解码输出导入为 Vulkan 纹理（零拷贝上屏），
        // 依赖倒置严守——后端仅依赖 IGpuFrameProducer 抽象，不感知 Vulkan 绑定细节。
        // 解析延迟到消费方（解码器）真正请求时才发生，且仅在 ApiType==Vulkan 时被解码器选用。
        builder.Services.AddSingleton(sp =>
            sp.GetRequiredService<VulkanRendererFactory>().CreateFrameProducer());
        builder.Services.AddSingleton<IGpuFrameProducer>(sp =>
            sp.GetRequiredService<VulkanGpuFrameProducer>());

        // 无空域合成桥（ISharedGpuSurfaceSource）注册 Vulkan 实现——「Vulkan 渲染 Vulkan 的」架构原则落地：
        // 本源产出<b>自身</b>的 Vulkan 外部内存/信号量句柄（VulkanOpaqueNtHandle / VulkanOpaquePosixFileDescriptor），
        // 由原生支持导入该句柄的宿主组合器（Vulkan 后端合成器）消费，不跨界喂 D3D11 组合器、
        // 不伪造 D3D11 句柄类型。仅在本 Vulkan 模块内注册，严守模块化与依赖倒置。
        // UI 层遍历 IEnumerable<ISharedGpuSurfaceSourceFactory> 选中首个 IsAvailable 且句柄被支持的工厂，
        // 故不在此硬编码任何「优先 D3D11 / 其次 Vulkan」分支。
        builder.Services.AddSingleton<VulkanSharedSurfaceSourceFactory>();
        builder.Services.AddSingleton<ISharedGpuSurfaceSourceFactory>(sp =>
            sp.GetRequiredService<VulkanSharedSurfaceSourceFactory>());

        // Android 追加 fd 形态工厂（VulkanOpaquePosixFileDescriptor）：交宿主合成器零拷贝导入。
        // fd 由宿主注入的同一 VkDevice 导入（dedicated 导入须同 device）；
        // 消费方导入自检失败时自动回退下一工厂（NativeImage 形态 / Skia）。
        // 与默认形态（VulkanNativeImage，Skia GPU 直采样回退）并存，消费方按契约自选。
        if (OperatingSystem.IsAndroid())
        {
            builder.Services.AddSingleton<ISharedGpuSurfaceSourceFactory>(sp =>
                new VulkanSharedSurfaceSourceFactory(
                    sp.GetRequiredService<VulkanRendererFactory>(),
                    sp.GetRequiredService<ILoggerFactory>(),
                    SharedGpuHandleKind.VulkanOpaquePosixFileDescriptor));
        }

        // 后端自动选择：启用且未显式指定时，Vulkan 作为候选默认 GPU 后端（与 D3D11 同构守卫）。
        // 默认仍面向无空域合成；独立 Win32 HWND 路径为 opt-in（由消费方显式 Attach HWND 启用）。
        if (builder.Options.EnableAutoBackendSelection && builder.Options.DefaultVideoRenderer is null)
        {
            builder.Options.DefaultVideoRenderer = typeof(VulkanRendererFactory);
        }

        return builder;
    }
}
