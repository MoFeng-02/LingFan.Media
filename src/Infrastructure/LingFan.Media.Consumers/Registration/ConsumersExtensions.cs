using System;
using LingFan.Media.Abstractions;
using LingFan.Media.Composition;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Consumers;

/// <summary>
/// 无头消费模块 DI 注册扩展。
/// </summary>
public static class ConsumersExtensions
{
    /// <summary>
    /// 注册无头（NoOp）视频渲染器工厂，使 MediaPlayer 在无 <c>VideoView</c> / 无窗口 / 无 GPU 设备下运行。
    /// 替代 <c>AddD3D11Renderer()</c> / <c>AddVulkanRenderer()</c> 等具体渲染器注册。
    /// 配合 <c>player.VideoFrameAvailable</c> 订阅或 <see cref="ProcessingFrameSink"/> 实现无头帧消费。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器（链式调用）。</returns>
    /// <remarks>此方法为同步配置，无 I/O。</remarks>
    public static MediaBuilder AddHeadlessRenderer(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<IVideoRendererFactory, NoOpVideoRendererFactory>();

        // 无头不创建 GPU 设备上下文：不注册 IGpuDeviceContext（具体渲染器工厂才注册）。
        // 依赖倒置保持：MediaPlayer 仅通过 IVideoRendererFactory 抽象解耦，NoOp 实现零外部引用。
        return builder;
    }

    /// <summary>
    /// 注册静音（NoOp）音频输出工厂，使 MediaPlayer 在"不想出声"的场景下运行——例如无 <c>VideoView</c> / CI / 转码 / ML 分析。
    /// 与 <see cref="AddHeadlessRenderer"/> 对称。注意：本方法只是把音频采样丢弃（NoOp），
    /// 与"宿主有没有音频设备"无关。
    /// 配合 <see cref="ProcessingFrameSink"/> 实现无头帧消费。
    /// </summary>
    /// <remarks>
    /// <para><b>要真的出声就换成平台音频输出</b>——本方法是"丢弃"，不是"静音播放"：</para>
    /// <list type="bullet">
    /// <item><description>Windows：<c>AddWasapiOutput()</c>（WASAPI 不依赖窗口，无头服务 / 控制台进程同样可用）。</description></item>
    /// <item><description>Android：<c>AddAAudioOutput()</c>（API 26+，延迟更低）或 <c>AddOpenSlesOutput()</c>（覆盖面更广）。</description></item>
    /// <item><description>Apple：<c>AddAvAudioEngineOutput()</c> 或 <c>AddCoreAudioOutput()</c>。</description></item>
    /// <item><description>Linux：<c>AddOpenALOutput()</c>（跨平台统一实现）。</description></item>
    /// </list>
    /// <para>这些扩展都由 <c>LingFan.Media.Outputs</c> 提供，且均不依赖窗口系统——有真实音频设备就该用它们。</para>
    /// <para>此方法为同步配置，无 I/O。</para>
    /// </remarks>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>构建器（链式调用）。</returns>
    public static MediaBuilder AddSilentAudioOutput(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<IAudioOutputFactory, NoOpAudioOutputFactory>();

        // 静音模式不打开音频设备：不注册 WASAPI。MediaPlayer 经 IMediaComponent 生命周期管理 NoOp 输出。
        // 依赖倒置保持：MediaPlayer 仅通过 IAudioOutputFactory 抽象解耦，NoOp 实现零外部引用。
        return builder;
    }
}
