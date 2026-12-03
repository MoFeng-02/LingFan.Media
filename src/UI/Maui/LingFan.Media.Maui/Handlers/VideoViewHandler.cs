using LingFan.Media.Abstractions;
using Microsoft.Maui.Handlers;

namespace LingFan.Media.Maui;

/// <summary>
/// <see cref="VideoView"/> 的 MAUI handler：创建平台视图并把它登记为渲染器的宿主画布。
/// </summary>
/// <remarks>
/// <para><b>为什么用自定义 handler 而不是 <c>GraphicsView</c></b>：MAUI 自带的
/// <c>GraphicsView</c> 在 Windows 上是 Win2D <c>CanvasControl</c> 包在 <c>UserControl</c> 里，
/// 但<b>不暴露底层 <c>CanvasDevice</c></b>——拿不到设备就无法做「解码纹理与绘制同设备」的零拷贝，
/// 且它的 Android 实现是 CPU 位图。因此本层自建 handler 直接持有原生控件。</para>
/// <para><b>平台视图的类型是弱类型</b>：<c>ViewHandler&lt;TVirtualView, TPlatformView&gt;</c> 的
/// <c>TPlatformView</c> 必须是<b>编译期已知</b>的类型，而本工程的 TFM 已按宿主裁剪
/// （Windows 宿主只有 <c>net10.0-windows...</c>），故这里直接用具体平台视图类型，
/// 不需要 <c>#if</c> 分叉。</para>
/// <para><b>生命周期</b>：<see cref="ConnectHandler"/> 里把平台视图交给控件（控件据此建立渲染器链），
/// <see cref="DisconnectHandler"/> 里先拆渲染器再释放 Win2D 设备，顺序不可换——
/// 渲染器的绘制回调还挂在画布上时释放设备会崩在原生侧。</para>
/// <para>AOT 兼容：sealed、无反射。</para>
/// </remarks>
public sealed class VideoViewHandler : ViewHandler<VideoView, Platforms.Windows.MauiVideoPlatformView>
{
    /// <summary>初始化 <see cref="VideoViewHandler"/> 的新实例。</summary>
    public VideoViewHandler() : base(new PropertyMapper<VideoView, VideoViewHandler>())
    {
    }

    /// <inheritdoc/>
    protected override Platforms.Windows.MauiVideoPlatformView CreatePlatformView()
    {
        var services = VirtualView.Services;
        var gpuContext = services?.GetService<IGpuDeviceContext>();
        var logger = services?.GetService<ILogger<VideoViewHandler>>();
        return new Platforms.Windows.MauiVideoPlatformView(gpuContext, logger);
    }

    /// <inheritdoc/>
    protected override void ConnectHandler(Platforms.Windows.MauiVideoPlatformView platformView)
    {
        base.ConnectHandler(platformView);
        VirtualView.AttachPlatformSurface(platformView);
    }

    /// <inheritdoc/>
    protected override void DisconnectHandler(Platforms.Windows.MauiVideoPlatformView platformView)
    {
        // 顺序：先让控件拆掉渲染器（它会退订画布的 Draw 事件），再释放 Win2D 设备。
        VirtualView.DetachPlatformSurface();
        platformView.ReleaseDevice();
        base.DisconnectHandler(platformView);
    }
}
