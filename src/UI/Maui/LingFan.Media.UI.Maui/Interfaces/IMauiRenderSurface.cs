using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui;

/// <summary>
/// MAUI 控件层向渲染器暴露的「宿主表面」契约：渲染器把帧画到哪里，由控件这一侧决定。
/// </summary>
/// <remarks>
/// <para><b>为什么需要它（而不是让渲染器直接吃 <see cref="IRenderTarget.NativeHandle"/>）</b>：
/// <see cref="IRenderTarget.NativeHandle"/> 是 <see cref="object"/>，各平台句柄语义完全不同
/// （Win32 HWND / 原生视图 / 共享纹理）。若渲染器自己去认句柄类型，就会出现
/// 「渲染器里堆满 <c>if (handle is XxxView)</c>」的平台分支，直接违反
/// 「适配器无状态、能力自报，渲染器骨架零句柄/API 分支」的上屏边界原则。</para>
/// <para><b>分工</b>：控件负责「拿到自己平台上的那块画布」（Windows 上是 Win2D <c>CanvasControl</c>，
/// Android 上是 <c>TextureView</c>，Apple 上是 <c>CAMetalLayer</c> 后备的 <c>UIView</c>），
/// 渲染器负责「把 <see cref="VideoFrame"/> 变成这块画布能画的内容并提交」。
/// 两者之间只交换本契约与 <see cref="VideoFrame"/>，不交换任何平台类型。</para>
/// <para><b>三条上屏通道（由渲染器按 <see cref="HandleType"/> 自选）</b>：</para>
/// <list type="bullet">
/// <item><b>画布通道</b>（<see cref="HandleType"/> = <see cref="RenderHandleType.None"/>）：渲染器经
/// <see cref="Canvas"/> 拿平台画布对象，把帧画进该对象的绘制面（Windows Win2D 走这条）。</item>
/// <item><b>原生窗口通道</b>（<see cref="HandleType"/> = <see cref="RenderHandleType.Pointer"/>）：渲染器经
/// <see cref="NativeHandle"/> 拿 <c>ANativeWindow*</c>，建立 EGL 窗口表面后自行交换缓冲（Android GLES 走这条）。</item>
/// <item><b>表面通道</b>（<see cref="HandleType"/> = <see cref="RenderHandleType.Surface"/>）：渲染器经
/// <see cref="NativeHandle"/> 拿宿主提供的 <c>CAMetalLayer*</c>，直接向图层提交可绘制层并上屏
/// （Apple iOS / Mac Catalyst 的 Metal 渲染器走这条）。</item>
/// </list>
/// <para>三条通道都<b>不挖孔</b>：画布、原生窗口与 Metal 图层都是视图树内的普通合成内容，其它控件可自由叠加。</para>
/// <para><b>线程模型</b>：<see cref="Canvas"/>、<see cref="NativeHandle"/>、
/// <see cref="IRenderTargetRedrawRequest.RequestRedraw"/> 均须在
/// UI 线程调用；渲染器不得跨线程持有 <see cref="Canvas"/>（平台控件只在 UI 线程有效）。
/// 但 <see cref="IRenderTarget"/> 侧要求 <c>Present</c> 在渲染线程执行——
/// 故渲染器必须自己把「贴到画布」这一步编组回 UI 线程，同时保证帧资源在编组期间仍然有效。</para>
/// <para><b>原子插拔</b>：一个渲染器只认一种宿主表面。平台不支持时，
/// 渲染器的 <c>Attach</c> 必须抛 <see cref="NotSupportedException"/> 让控件回退到下一个渲染器，
/// 而不是静默降级——这保证「谁在真正上屏」始终可判定。</para>
/// </remarks>
public interface IMauiRenderSurface : IRenderTargetRedrawRequest
{
    /// <summary>
    /// 平台画布对象（Windows 上是 <c>Microsoft.Graphics.Canvas.UI.Xaml.CanvasControl</c>，
    /// Android 上是 <c>Android.Views.TextureView</c>）。
    /// </summary>
    /// <remarks>
    /// 类型为 <see cref="object"/> 是刻意的：契约层不得引用任何平台类型。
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
    /// 宿主表面当前是否可绘制。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么需要它</b>：Android 的 <c>TextureView</c> 在 <c>SurfaceTexture</c> 就绪前
    /// 拿不到 <c>ANativeWindow*</c>（框架异步回调）。若此时就去 <c>Attach</c> 渲染器，
    /// 渲染器必然抛异常而被控件拉黑，等表面真就绪时已经没有渲染器可用了。</para>
    /// <para>控件据此<b>推迟</b>建链：<see cref="IsAvailable"/> 为 false 时不动渲染器链，
    /// 等 <see cref="AvailabilityChanged"/> 到来再试。Windows 上恒为 true。</para>
    /// </remarks>
    bool IsAvailable { get; }

    /// <summary>渲染器应当使用的句柄类型（决定走画布通道还是原生窗口通道）。</summary>
    RenderHandleType HandleType { get; }

    /// <summary>
    /// 原生句柄（<see cref="HandleType"/> 为 <see cref="RenderHandleType.Pointer"/> 或
    /// <see cref="RenderHandleType.Surface"/> 时有效）。
    /// </summary>
    /// <remarks>
    /// Android 上承载 <c>ANativeWindow*</c>（由 <c>TextureView.SurfaceTexture</c> 派生）；
    /// Apple 上承载 <c>CAMetalLayer*</c>（由平台视图的后备图层提供）。
    /// <see cref="HandleType"/> 为 <see cref="RenderHandleType.None"/> 时返回 0，渲染器不得读取。
    /// 所有权归平台视图：渲染器只在 <c>Attach</c> 期间借用，不得释放。
    /// </remarks>
    nint NativeHandle { get; }

    /// <summary>
    /// 宿主表面的可绘制性发生变化（就绪 / 失效 / 尺寸变更），控件应重建渲染器链。
    /// </summary>
    /// <remarks>
    /// <para>可能由 UI 线程或平台回调线程触发；订阅方须自行编组。</para>
    /// <para>语义是「重建」而非「增量更新」：句柄与缓冲尺寸都可能已变，
    /// 增量修补容易留下按旧尺寸创建的 EGL 表面。重建代价是一次 Attach，可接受。</para>
    /// </remarks>
    event EventHandler? AvailabilityChanged;
}
