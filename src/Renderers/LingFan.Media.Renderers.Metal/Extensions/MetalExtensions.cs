using LingFan.Media.Abstractions;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Metal 渲染器 DI 注册扩展方法。
/// </summary>
/// <remarks>
/// <para>使用模式：<code>services.AddLingFanMedia().AddMetalRenderer()</code></para>
/// <para>注册 <see cref="MetalRendererFactory"/> 为 Singleton。
/// 工厂 <c>Create()</c> 返回的 <see cref="MetalRenderer"/> 为 Apple（macOS / iOS / Mac Catalyst）Metal 上屏后端，
/// 支持 YUV 转 RGB、RGB 直通与软帧 GPU 缩放（MSL 运行期编译）。</para>
/// <para>此方法为同步配置（config 分类），无 I/O。</para>
/// <para><b>DI 模式（与 D3D11 / Vulkan / 桌面 OpenGL / OpenGL ES 一致）</b>：先以具体类型 <see cref="MetalRendererFactory"/> 为单一真源注册 Singleton，
/// 再由它派生契约服务 <see cref="IVideoRendererFactory"/>。不要直接
/// <c>AddSingleton&lt;IVideoRendererFactory, MetalRendererFactory&gt;()</c>：
/// 宿主之后注册别的渲染器（无头探针、装饰器包裹、或显式指定另一默认后端）时，
/// 后注册者胜出，任何 <c>(MetalRendererFactory)sp.GetRequiredService&lt;IVideoRendererFactory&gt;()</c>
/// 的强制转换都会抛 <see cref="InvalidCastException"/>。具体类型为单一真源后，跨渲染器组合天然成立。</para>
/// <para><b>何时调用</b>：仅 Apple 宿主注册流程中调用，作为 Metal 上屏后端。
/// 非 Apple 宿主（Windows 桌面 GL / Linux / Android）不应调用——本渲染器 <see cref="MetalRenderer.Attach"/> 对非 Apple 抛 PNS。</para>
/// <para><b>自动选择守卫（先到先得）</b>：与 D3D11/Vulkan/桌面 OpenGL/OpenGL ES 相同——仅当 <c>DefaultVideoRenderer</c> 尚为空时设为 Metal 工厂类型。
/// 故 Apple 宿主若先 <c>AddVulkanRenderer()</c>（Vulkan 抢占默认），再 <c>AddMetalRenderer()</c>，
/// Metal 不抢占、作为兜底；若仅注册 Metal（无 Vulkan），则 Metal 成为默认。</para>
/// <para><b>零拷贝注册</b>：Apple 运行时同时注册 <see cref="MetalGpuFrameProducer"/>（Singleton，
/// 双契约 <see cref="IGpuFrameProducer"/> + <see cref="IGpuDeviceContext"/>），解码后端经中立桥
/// 把 IOSurface 零拷贝导入为 MTLTexture。非 Apple 平台不注册，
/// 解码后端拿不到生产者时按契约走软解回退。</para>
/// </remarks>
public static class MetalExtensions
{
    /// <summary>
    /// 注册 Metal 渲染器（macOS / iOS：Apple 上屏后端）。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddMetalRenderer(this MediaBuilder builder)
        => builder.AddMetalRenderer(selectDefaultRenderer: true);

    /// <summary>
    /// 注册 Metal 渲染器（macOS / iOS / Mac Catalyst：Apple 上屏后端）。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <param name="selectDefaultRenderer">
    /// 是否在 <see cref="MediaOptions.EnableAutoBackendSelection"/> 为 true 且
    /// <see cref="MediaOptions.DefaultVideoRenderer"/> 为空时把 Metal 设为默认渲染器。
    /// 由 UI 控件宿主按绘制面建链的场景传 false（控件不读该选项）。
    /// </param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddMetalRenderer(this MediaBuilder builder, bool selectDefaultRenderer)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // 先以具体类型作为单一真源注册 Singleton，再由它派生契约服务。
        // 不得写 `(MetalRendererFactory)sp.GetRequiredService<IVideoRendererFactory>()`：
        // 后注册的渲染器会胜出，该强制转换直接 InvalidCastException。
        // 工厂 ctor 为 public（DI + AOT 源生成器只解析 public ctor），MS DI 自动解析 ILogger<MetalRenderer>。
        builder.Services.AddSingleton<MetalRendererFactory>();
        builder.Services.AddSingleton<IVideoRendererFactory>(sp => sp.GetRequiredService<MetalRendererFactory>());

        // 零拷贝生产者 + 设备上下文（仅 Apple 运行时注册；构造不触碰原生，设备延迟到首次预检/导入）。
        // 双契约同源单例：解码器经 IGpuFrameProducer.TryImport 导入 IOSurface，经 IGpuDeviceContext 查询设备。
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst())
        {
            builder.Services.AddSingleton<MetalGpuFrameProducer>();
            builder.Services.AddSingleton<IGpuFrameProducer>(sp => sp.GetRequiredService<MetalGpuFrameProducer>());
            builder.Services.AddSingleton<IGpuDeviceContext>(sp => sp.GetRequiredService<MetalGpuFrameProducer>());
            builder.Services.AddSingleton<MetalSharedSurfaceSourceFactory>();
            builder.Services.AddSingleton<ISharedGpuSurfaceSourceFactory>(
                sp => sp.GetRequiredService<MetalSharedSurfaceSourceFactory>());
        }

        // 自动选择：仅当 DefaultVideoRenderer 尚为空时设 Metal 为默认（先到先得）。
        // Apple 宿主先 AddVulkanRenderer 则 Vulkan 抢默认、Metal 兜底；非 Apple 桌面后端先抢默认。
        if (selectDefaultRenderer
            && builder.Options.EnableAutoBackendSelection
            && builder.Options.DefaultVideoRenderer is null)
        {
            builder.Options.DefaultVideoRenderer = typeof(MetalRendererFactory);
        }

        return builder;
    }
}
