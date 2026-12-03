namespace LingFan.Media.Abstractions;

/// <summary>
/// 渲染目标的「请求重绘」能力（可选契约）。
/// </summary>
/// <remarks>
/// <para><b>为什么是可选契约而不是直接写进 <see cref="IRenderTarget"/></b>：
/// 只有「内容由渲染器主动写入画布、需要宿主合成器再刷一拍」的渲染目标才需要它
/// （例如 Android 的 <c>TextureView</c>、Windows 的 Win2D <c>CanvasControl</c>）。
/// 离屏目标、由渲染器自己驱动重绘循环的目标都不需要，给它们加一个强制成员会强迫出无意义的空实现。</para>
/// <para><b>渲染器侧的用法</b>：渲染器写完一帧、提交缓冲之后调用一次，触发宿主下一拍上屏。
/// 渲染器用 <c>target is IRenderTargetRedrawRequest</c> 能力自报，认不出就跳过——
/// 这样渲染器骨架里不出现任何平台类型，符合「适配器无状态、能力自报」的上屏边界原则。</para>
/// <para><b>线程模型</b>：实现须自行把调用编组到宿主 UI 线程；重复调用应可由平台合成调度合并。</para>
/// </remarks>
public interface IRenderTargetRedrawRequest
{
    /// <summary>请求一次重绘，触发宿主平台在下一拍上屏当前画布内容。</summary>
    void RequestRedraw();
}
