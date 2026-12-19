using AwAUI.Graphics.Interop;
using AwAUI.UI;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 可交由 <see cref="VideoView"/> 挂载的 AwAUI 视频渲染器。
/// </summary>
/// <remarks>
/// <para>渲染器的帧来源与普通 <see cref="IVideoRenderer"/> 相同：播放管线线程调用 <see cref="IVideoRenderer.Present"/>，
/// 渲染器把待上屏数据放入线程安全的交接槽；AwAUI UI 线程则通过
/// <see cref="OnInteropReady"/>、<see cref="OnRenderTick"/>、<see cref="OnContextLost"/> 驱动真正的纹理导入、
/// 发布与退场资源回收。</para>
/// <para>控件只通过本接口访问渲染器，不依赖任何具体平台实现。</para>
/// </remarks>
public interface IAwAuiVideoRenderer : IVideoRenderer
{
    /// <summary>交给 AwAUI <c>GpuViewport.Surface</c> 的外部表面（由渲染器持有并释放）。</summary>
    GpuSurface Surface { get; }

    /// <summary>AwAUI GPU 互操作当前是否可用（不可用时硬件帧走 CPU 回读位图）。</summary>
    bool IsGpuInteropActive { get; }

    /// <summary>
    /// 等待 AwAUI 报告一次 GPU 互操作状态（含不可用结论）。
    /// </summary>
    /// <param name="timeout">等待上限。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>GPU 互操作可用返回 <see langword="true"/>；不可用或超时返回 <see langword="false"/>。</returns>
    Task<bool> WaitForInteropAsync(TimeSpan timeout, CancellationToken ct = default);

    /// <summary>AwAUI 视口完成首次布局后由其 UI 线程回调，用于记录互操作能力。</summary>
    /// <param name="args">视口就绪参数。</param>
    void OnInteropReady(GpuViewportReadyEventArgs args);

    /// <summary>AwAUI 每帧渲染节拍（UI 渲染线程），用于发布待上屏帧并回收退场资源。</summary>
    /// <param name="args">视口帧参数。</param>
    void OnRenderTick(GpuViewportFrameEventArgs args);

    /// <summary>AwAUI GPU 互操作上下文丢失（UI 线程），后续帧需切到回退路径。</summary>
    void OnContextLost();
}
