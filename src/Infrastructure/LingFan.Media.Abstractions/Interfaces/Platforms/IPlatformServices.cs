using System.Runtime.InteropServices;

namespace LingFan.Media.Platforms;

/// <summary>描述平台已接入的硬件解码和 GPU 互操作路径。</summary>
/// <remarks>
/// <para>本接口仅提供能力查询，不创建解码器或 GPU 设备。具体实例由
/// <see cref="LingFan.Media.Abstractions.IVideoDecoderFactory"/>、<see cref="LingFan.Media.Abstractions.IVideoRendererFactory"/> 和
/// <see cref="LingFan.Media.Abstractions.IGpuDeviceContext"/> 管理，避免重复的设备所有权与初始化生命周期。</para>
/// <para>能力属性是平台级路径声明，不代表当前设备、会话配置或单帧结果。
/// 会话是否实际使用硬解以 <see cref="LingFan.Media.Abstractions.IVideoDecoder.IsHardwareAccelerated"/> 为准，
/// 零拷贝路径在设备、渲染器或配置不满足条件时可回落到 CPU 拷贝。</para>
/// </remarks>
public interface IPlatformServices
{
    /// <summary>当前平台。</summary>
    OSPlatform Platform { get; }

    /// <summary>是否已接入硬件解码后端；不表示每个会话都实际使用硬解。</summary>
    bool SupportsHardwareDecode { get; }

    /// <summary>是否已接入解码输出到 GPU 渲染的互操作路径；不表示每一帧都走该路径。</summary>
    bool SupportsGPUInterop { get; }
}
