namespace LingFan.Media.Backends.OpenHarmony;

/// <summary>
/// OpenHarmony 后端（AVSource/AVDemuxer 解封装 + AVCodec Buffer 模式解码）配置。
/// </summary>
/// <remarks>
/// <para>纯 POCO，Singleton 注册。解析它不触碰任何原生（开箱即用原则）：
/// 原生初始化延迟到 demuxer.OpenAsync / decoder.Initialize 时执行。</para>
/// </remarks>
public sealed class OpenHarmonyOptions
{
    /// <summary>
    /// 是否优先选择硬件解码器（经能力查询按类别选组件）。
    /// </summary>
    /// <remarks>
    /// <para>默认 true：能力查询命中硬件组件则按组件名创建；硬件组件创建或初始化失败时
    /// 回落软件组件并记录告警。当前版本解码输出为 Buffer 模式 CPU 帧（YUV），
    /// 硬解仅指解码计算在硬件执行；GPU 零拷贝出帧由后续里程碑承载。</para>
    /// <para>显式设 false 可强制软件解码（诊断对照用）。</para>
    /// </remarks>
    public bool PreferHardwareDecoder { get; set; } = true;
}