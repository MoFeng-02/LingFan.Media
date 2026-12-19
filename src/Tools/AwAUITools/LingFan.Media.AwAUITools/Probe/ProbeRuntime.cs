using AwAUI.UI;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// 各平台入口写入、自动化会话读取的运行期状态（宿主、实际渲染后端与降级计数）。
/// </summary>
internal static class ProbeRuntime
{
    /// <summary>AwAUI 构建器或 iOS 入口创建出的当前 <see cref="UIHost"/>。</summary>
    internal static UIHost? Host { get; set; }

    /// <summary>AwAUI 实际渲染后端的名字（诊断用）。</summary>
    internal static string? RendererName { get; set; }

    /// <summary>AwAUI 渲染后端上报的降级消息总数（诊断用）。</summary>
    internal static long DegradedCount;
}
