using LingFan.Media.Abstractions;
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.Maui;
using LingFan.Media.Renderers.D3D11;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.MauiProbe;

/// <summary>
/// 探针应用入口：装配 MAUI 控件 handler + 媒体管线 + 共享 D3D11 设备。
/// </summary>
/// <remarks>
/// <para><b>注册顺序即零拷贝的关键</b>：<c>AddD3D11Renderer()</c> 先把共享 <c>ID3D11Device</c>
/// 注册为 <c>IGpuDeviceContext</c>，<c>AddMauiVideoRenderer()</c> 再把该上下文交给 Win2D 渲染器——
/// 于是「解码产出纹理的设备」与「D2D 绘制设备的来源」是同一个设备，
/// <c>CreateBitmapFromDxgiSurface</c> 的硬性前提（同一 D3D11 设备）才成立。</para>
/// <para><b>为什么不用 MediaFoundation 后端</b>：MF 的 DXVA 走 MFT 内部，产出的是系统内存帧（半硬解），
/// 拿不到可被 D2D 直接采样的 D3D11 纹理。FFmpeg 的 D3D11VA 才是真零拷贝链路。</para>
/// <para><b>探针只验视频上屏</b>：音频用静默输出，避免声音与音频设备依赖干扰结论。</para>
/// </remarks>
public static class MauiProgram
{
    /// <summary>构建 MAUI 应用。</summary>
    /// <returns>已装配的 <see cref="MauiApp"/>。</returns>
    public static MauiApp CreateMauiApp()
    {
        MauiAppBuilder builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>()
            .UseLingFanMediaVideo()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

#if DEBUG
        // 控制台日志是探针的主要观察通道：渲染器链选型、帧转换失败原因、健康度信号都在这里。
        builder.Logging.AddDebug();
        builder.Logging.AddConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Information);
#endif

        // 媒体管线：FFmpeg（D3D11VA 硬解） + D3D11 渲染器（提供共享设备） + MAUI Win2D 渲染器。
        MediaBuilder media = builder.Services.AddLingFanMedia()
            .AddFFmpeg(o =>
            {
                o.FFmpegLibraryPath = AppContext.BaseDirectory;
                o.LogLevel = 16; // AV_LOG_ERROR：探针只关心错误，避免刷屏
                o.HardwareAcceleration = true;
            });

        media.AddD3D11Renderer();
        media.AddMauiVideoRenderer();
        media.AddSilentAudioOutput();

        return builder.Build();
    }
}
