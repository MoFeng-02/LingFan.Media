using LingFan.Media.Abstractions;

namespace LingFan.Media.Maui;

/// <summary>
/// MAUI 控件层向渲染器暴露的「宿主表面」契约：渲染器把帧画到哪里，由控件这一侧决定。
/// </summary>
/// <remarks>
/// <para><b>为什么需要它（而不是让渲染器直接吃 <see cref="IRenderTarget.NativeHandle"/>）</b>：
/// <see cref="IRenderTarget.NativeHandle"/> 是 <see cref="object"/>，各平台句柄语义完全不同
/// （Win32 HWND / 原生视图 / 共享纹理）。若渲染器自己去认句柄类型，就会出现
/// 「渲染器里堆满 <c>if (handle is XxxView)</c>」的平台分支，直接违反
/// <c>.memory/.rule.md</c> 第六章第 3 条「适配器无状态、能力自报，渲染器骨架零句柄/API 分支」。</para>
/// <para><b>分工</b>：控件负责「拿到自己平台上的那块画布」（Windows 上是 Win2D <c>CanvasControl</c>），
/// 渲染器负责「把 <see cref="VideoFrame"/> 变成这块画布能画的位图并提交」。
/// 两者之间只交换本契约与 <see cref="VideoFrame"/>，不交换任何平台类型。</para>
/// <para><b>线程模型</b>：<see cref="Canvas"/> 的取值与 <see cref="RequestRedraw"/> 均须在 UI 线程调用；
/// 渲染器不得跨线程持有 <see cref="Canvas"/>（平台控件只在 UI 线程有效）。
/// 但 <see cref="IRenderTarget"/> 侧要求 <c>Present</c> 在渲染线程执行——
/// 故渲染器必须自己把「贴到画布」这一步编组回 UI 线程，同时保证帧资源在编组期间仍然有效。</para>
/// <para><b>原子插拔</b>：一个渲染器只认一种宿主表面。平台不支持时，
/// 渲染器的 <c>Attach</c> 必须抛 <see cref="NotSupportedException"/> 让控件回退到下一个渲染器，
/// 而不是静默降级——这保证「谁在真正上屏」始终可判定。</para>
/// </remarks>
public interface IMauiRenderSurface
{
    /// <summary>
    /// 平台画布对象（Windows 上是 <c>Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl</c>）。
    /// </summary>
    /// <remarks>
    /// 类型为 <see cref="object"/> 是刻意的：契约层不得引用任何平台类型（规则四·第 4 条）。
    /// 渲染器在自己的平台实现里 <c>as</c> 成具体类型，认不出就抛 <see cref="NotSupportedException"/>。
    /// 仅在平台视图就绪后非 null；渲染器只在 <c>Attach</c> 之后读取。
    /// </remarks>
    object Canvas { get; }

    /// <summary>画布当前可绘制区域的像素宽度（控件尺寸 × 缩放）。</summary>
    int PixelWidth { get; }

    /// <summary>画布当前可绘制区域的像素高度。</summary>
    int PixelHeight { get; }

    /// <summary>DPI 缩放系数（96 DPI = 1.0）。</summary>
    float Scale { get; }

    /// <summary>画面的显示适配方式（填充 / 信箱 / 裁剪），由控件属性决定，渲染器据此算目标矩形。</summary>
    AspectRatioMode AspectRatio { get; }

    /// <summary>
    /// 请求一次重绘（渲染器已把新帧写进画布后调用，触发平台合成器下一拍上屏）。
    /// </summary>
    /// <remarks>实现须自行编组到 UI 线程；重复调用可合并。</remarks>
    void RequestRedraw();
}
