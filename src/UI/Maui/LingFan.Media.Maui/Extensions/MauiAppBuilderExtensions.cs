using LingFan.Media.Abstractions;
using Microsoft.Extensions.DependencyInjection;

#if WINDOWS
using LingFan.Media.Maui.Platforms.Windows.Presenters;
#endif

#if ANDROID
using LingFan.Media.Renderers.OpenGLES;
using Microsoft.Extensions.Logging.Abstractions;
#endif

namespace LingFan.Media.Maui;

/// <summary>
/// MAUI 层的注册入口：把 <see cref="VideoView"/> 的 handler 与平台渲染器接进 DI。
/// </summary>
/// <remarks>
/// <para><b>两步分离</b>：<see cref="UseLingFanMediaVideo"/> 是 MAUI 应用级配置（注册 handler，
/// 必须在 <c>MauiProgram.CreateMauiApp</c> 里对 <c>MauiAppBuilder</c> 调用）；
/// <see cref="AddMauiVideoRenderer"/> 是媒体服务级配置（把渲染器工厂加进 <c>MediaBuilder</c>）。
/// 两者都做，视频才会真正上屏。</para>
/// <para><b>为什么渲染器工厂走 <c>MediaBuilder</c> 而不是直接 <c>IServiceCollection</c></b>：
/// 控件按 <c>IEnumerable&lt;IVideoRendererFactory&gt;</c> 的<b>注册顺序</b>建回退链，
/// 顺序即优先级。统一经 <c>MediaBuilder</c> 注册，保证「谁先注册谁先试」这个契约
/// 在所有 UI 层（Avalonia / MAUI）里语义一致。</para>
/// <para><b>两条平台通道</b>：Windows 走「画布通道」——Win2D <c>CanvasControl</c>，
/// 渲染器把帧画进它的绘制会话；Android 走「原生窗口通道」——<c>TextureView</c> 的
/// <c>ANativeWindow*</c> 交给 GLES 渲染器做 EGL 表面。两条通道都无空域。</para>
/// <para><b>零拷贝需要宿主先注册 GPU 设备</b>（仅 Windows）：<c>AddD3D11Renderer()</c> 会把
/// <c>IGpuDeviceContext</c>（含共享 <c>ID3D11Device</c>）注册进 DI。没有它，
/// 本层的 Win2D 渲染器仍能工作但只能渲染软件帧（硬解帧会被跳过并记日志）。
/// 顺序：先 <c>AddD3D11Renderer()</c>，再 <c>AddMauiVideoRenderer()</c>。
/// Android 的 AHB 零拷贝不需要工厂级设备上下文：EGLImage 是 display 级对象，
/// 渲染器用自己 EGL 表面的 display 导入即可。</para>
/// <para>AOT 兼容：无反射、无动态类型。</para>
/// </remarks>
public static class MauiAppBuilderExtensions
{
    /// <summary>
    /// 注册 <see cref="VideoView"/> 的 handler（MAUI 应用级配置）。
    /// </summary>
    /// <param name="builder">MAUI 应用构建器。</param>
    /// <returns>同一个 <paramref name="builder"/>，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> 为 null。</exception>
    public static MauiAppBuilder UseLingFanMediaVideo(this MauiAppBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ConfigureMauiHandlers(handlers => handlers.AddHandler<VideoView, VideoViewHandler>());
        return builder;
    }

    /// <summary>
    /// 注册 MAUI 的平台视频渲染器（媒体服务级配置）。
    /// </summary>
    /// <param name="builder">媒体构建器。</param>
    /// <returns>同一个 <paramref name="builder"/>，便于链式调用。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> 为 null。</exception>
    /// <remarks>
    /// <para><b>不设置 <c>DefaultVideoRenderer</c></b>：那个选项是「无头渲染」场景的默认选择，
    /// 与「控件内上屏」是两条路。控件自己按注册顺序建链，不读该选项。</para>
    /// <para><b>工厂是单例</b>：它不持有原生资源，但单例能让所有控件共享同一份
    /// <see cref="IGpuDeviceContext"/> 引用（Windows），避免每个控件重复解析。</para>
    /// <para><b>当前只实现 Windows 与 Android</b>：其余平台无对应实现，
    /// 调用本方法会抛 <see cref="PlatformNotSupportedException"/>，不注册任何工厂、不虚报成功。</para>
    /// </remarks>
    public static MediaBuilder AddMauiVideoRenderer(this MediaBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

#if WINDOWS
        builder.Services.AddSingleton<IVideoRendererFactory>(sp => new Win2DVideoRendererFactory(
            sp.GetService<ILogger<Win2DVideoRendererFactory>>(),
            sp.GetService<IGpuDeviceContext>()));
#elif ANDROID
        builder.Services.AddSingleton<IVideoRendererFactory>(sp => new OpenGLESRendererFactory(
            sp.GetService<ILogger<OpenGLESRenderer>>() ?? NullLogger<OpenGLESRenderer>.Instance));
#else
        throw new PlatformNotSupportedException(
            "MAUI 视频渲染器目前仅实现 Windows（Win2D）与 Android（GLES）；" +
            "当前目标平台无对应实现，不注册任何工厂。");
#endif

        return builder;
    }
}
