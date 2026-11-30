namespace LingFan.Media.Backends.Apple;

/// <summary>
/// Apple 后端（AVAssetReader passthrough + VideoToolbox 解码）配置。
/// </summary>
/// <remarks>
/// <para>纯 POCO，Singleton 注册。解析它不触碰任何原生（开箱即用原则）：
/// 原生初始化延迟到 demuxer.OpenAsync / decoder.Initialize 时执行。</para>
/// <para>构造与注册阶段只持有配置，绝不在注册期要求 AVFoundation/VideoToolbox 在场。</para>
/// </remarks>
public sealed class AppleOptions
{
    /// <summary>
    /// 是否启用 VideoToolbox 零拷贝上屏（CVPixelBuffer -> IOSurface -> Metal 纹理）。
    /// </summary>
    /// <remarks>
    /// <para><b>默认开启（零拷贝是默认选择，CPU 是兜底）</b>：解码器初始化时经
    /// <see cref="IGpuFrameProducer.IsImportSupported"/> 预检 Metal 消费侧——
    /// 生产者可用则走 IOSurface 零拷贝；不可用（无 Metal 渲染器注册 / 非 Apple GPU / 导入失败）
    /// 自动回落软件拷贝路径并打印告警，播放不受影响。</para>
    /// <para>逐帧导入仍以 <see cref="IGpuFrameProducer.TryImport"/> 行为判据兜底
    /// （能力自报 + 行为副作用双判据，S_OK不等于被接受）：单帧导入失败即该帧回落软拷贝。</para>
    /// <para>显式设 false 可强制全程软帧（诊断对照用）。</para>
    /// </remarks>
    public bool EnableVideoToolboxZeroCopy { get; set; } = true;
}
