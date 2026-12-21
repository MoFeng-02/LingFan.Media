using Microsoft.Maui.Handlers;

namespace LingFan.Media.UI.Maui;

// VideoView 的 MAUI handler（平台无关骨架，部分类，按平台拆分实现，编译期按 TFM 只编进一个）。
//
// 为什么必须按平台分文件：ViewHandler<TVirtualView, TPlatformView> 的 TPlatformView 必须是
// 编译期已知的具体类型，而本工程多目标（net10.0-windows... / net10.0-android）。
// MAUI SingleProject 会按 TFM 自动裁剪 Platforms/<平台>/ 目录，但本文件在 Handlers/ 下，
// 不参与裁剪——若把平台视图类型写死在这里，另一个 TFM 就会因类型不存在而 CS0246。
// 因此：骨架（本文件）只放与平台无关的生命周期编排，平台视图的构造/连接/断开设为抽象成员，
// 由 Platforms/<平台>/VideoViewHandler.<平台>.cs 提供实现。
/// <summary>
/// <see cref="VideoView"/> 的 MAUI handler：把控件与平台视图（渲染器的宿主画布）接起来。
/// </summary>
/// <remarks>
/// <para><b>为什么用自定义 handler 而不是 <c>GraphicsView</c></b>：MAUI 自带的
/// <c>GraphicsView</c> 在 Windows 上是 Win2D <c>CanvasControl</c> 包在 <c>UserControl</c> 里，
/// 但<b>不暴露底层 <c>CanvasDevice</c></b>——拿不到设备就无法做「解码纹理与绘制同设备」的零拷贝；
/// 且它的 Android 实现是 CPU 位图，拿不到 <c>ANativeWindow*</c>。因此本层自建 handler 直接持有原生控件。</para>
/// <para><b>分平台结构</b>：本类只声明「平台视图类型」与三段生命周期钩子，
/// 具体平台视图由 <c>Platforms/Windows</c> 与 <c>Platforms/Android</c> 下的部分类提供。
/// 这样 Handlers/ 目录可以同时存在于两个 TFM 而不含任何 <c>#if</c>（共享层零平台宏）。</para>
/// <para><b>生命周期顺序不可换</b>：<see cref="ConnectHandler"/> 里把平台视图交给控件（控件据此建渲染器链）；
/// <see cref="DisconnectHandler"/> 里<b>先</b>让控件拆渲染器，<b>再</b>释放平台资源——
/// 渲染器的绘制回调还挂在画布上时释放设备会崩在原生侧。</para>
/// <para>AOT 兼容：sealed、无反射。</para>
/// </remarks>
public sealed partial class VideoViewHandler : ViewHandler<VideoView, MauiVideoPlatformView>
{
    /// <summary>初始化 <see cref="VideoViewHandler"/> 的新实例。</summary>
    public VideoViewHandler() : base(new PropertyMapper<VideoView, VideoViewHandler>())
    {
    }

    /// <inheritdoc/>
    protected override MauiVideoPlatformView CreatePlatformView() => CreatePlatformViewCore();

    /// <inheritdoc/>
    protected override void ConnectHandler(MauiVideoPlatformView platformView)
    {
        base.ConnectHandler(platformView);

        // 平台视图在构造函数里就已完成原生控件的创建与事件挂接；
        // 这里把它登记为控件的宿主表面，控件随即尝试建立渲染器链。
        VirtualView.AttachPlatformSurface(platformView);
    }

    /// <inheritdoc/>
    protected override void DisconnectHandler(MauiVideoPlatformView platformView)
    {
        // 顺序：先让控件拆掉渲染器（它会退订画布的绘制事件并 Dispose 渲染器），再释放平台资源。
        VirtualView.DetachPlatformSurface();
        ReleasePlatformResources(platformView);
        base.DisconnectHandler(platformView);
    }

    /// <summary>创建平台视图（由 <c>Platforms/&lt;平台&gt;/VideoViewHandler.&lt;平台&gt;.cs</c> 实现）。</summary>
    /// <returns>已创建原生控件、但尚未登记到控件的平台视图。</returns>
    private partial MauiVideoPlatformView CreatePlatformViewCore();

    /// <summary>释放平台资源（由平台部分类实现；无资源可释放时可为空实现）。</summary>
    /// <param name="platformView">即将被断开的平台视图。</param>
    private partial void ReleasePlatformResources(MauiVideoPlatformView platformView);
}
