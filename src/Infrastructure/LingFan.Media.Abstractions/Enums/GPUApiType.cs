namespace LingFan.Media.Abstractions;

/// <summary>
/// GPU API 类型。
/// </summary>
public enum GPUApiType : int
{
    /// <summary>Direct3D 11（Windows）。</summary>
    D3D11,
    /// <summary>Vulkan（Windows/Linux/Android）。</summary>
    Vulkan,
    /// <summary>Metal（macOS/iOS）。</summary>
    Metal,
    /// <summary>OpenGL（桌面兼容备用）。</summary>
    OpenGL,

    /// <summary>未自报（过渡值）。实现须覆写自报真实 API；
    /// 消费方见本值应视为无法确认，走保守路径（CPU 回读或拒绝直采）。</summary>
    Unknown = 4
}
