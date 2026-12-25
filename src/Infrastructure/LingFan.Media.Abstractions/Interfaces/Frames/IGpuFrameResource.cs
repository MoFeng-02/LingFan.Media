namespace LingFan.Media.Abstractions;

/// <summary>设备侧视频帧承载标记，包括纹理和平台原生 GPU 缓冲。</summary>
/// <remarks>
/// 仅表示帧不是 CPU 软件资源，不代表可直接用于任意 GPU API。
/// 纹理访问使用 <see cref="IGpuTextureResource"/>；平台缓冲通过具体中立描述符导入。
/// </remarks>
public interface IGpuFrameResource : IFrameResource
{
}
