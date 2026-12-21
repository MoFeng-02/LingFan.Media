using LingFan.Media.Abstractions;
using LingFan.Media.Composition;
using LingFan.Media.Consumers;
using LingFan.Media.Extensions;
using LingFan.Media.UI.Maui;
using Microsoft.Extensions.Logging;
using LingFan.Media.Backends.MediaFoundation;


#if WINDOWS
using LingFan.Media.Backends.FFmpeg;
using LingFan.Media.Renderers.D3D11;
#elif ANDROID
using LingFan.Media.Backends.MediaCodec;
using LingFan.Media.Renderers.OpenGLES;
using LingFan.Media.Outputs.OpenSLES;
#elif IOS || MACCATALYST
using LingFan.Media.Backends.Apple;
#if IOS
using LingFan.Media.Outputs.AVAudioEngine;
#elif MACCATALYST
using LingFan.Media.Outputs.CoreAudio;
#endif
#endif

namespace LingFan.Media.MauiProbe;

/// <summary>
/// 探针应用入口：装配 MAUI 控件 handler + 媒体管线 + 平台硬解/渲染链路。
/// </summary>
/// <remarks>
/// <para><b>三条平台链路，目标同一个：帧不落 CPU 就上屏。</b></para>
/// <para><b>Windows</b>：<c>AddD3D11Renderer()</c> 先把共享 <c>ID3D11Device</c> 注册为
/// <c>IGpuDeviceContext</c>，<c>AddMauiVideoRenderer()</c> 再把该上下文交给 Win2D 渲染器——
/// 于是「解码产出纹理的设备」与「D2D 绘制设备的来源」是同一个设备，
/// <c>CreateBitmapFromDxgiSurface</c> 的硬性前提（同一 D3D11 设备）才成立。
/// 解码走 FFmpeg 的 D3D11VA：解码纹理与上述共享设备同源，可被 D2D 直接采样。
/// MediaFoundation 的 DXVA 同样交付 DXGI 纹理（零拷贝已验证），但纹理位于解码器
/// 自有的 D3D11 设备，与 Win2D 的 CanvasDevice 非同一设备，
/// <c>CreateBitmapFromDxgiSurface</c> 的同设备前提不成立，故本探针不选 MF。</para>
/// <para><b>Android</b>：MediaCodec 硬解直接输出到 <c>SurfaceTexture</c>，桥接线程把
/// OES 纹理渲进 <c>AHardwareBuffer</c>（RGBA）；GLES 渲染器把该 AHB 经 EGLImage 导入为
/// 普通 2D 纹理后直接采样绘制到 <c>TextureView</c> 的 <c>ANativeWindow</c>。
/// 全程 GPU，不经 CPU。AHB 零拷贝需要 <c>EnableHardwareZeroCopy = true</c> 才会产出
/// AHardwareBuffer 帧（默认 false 是保守策略：拿不到零拷贝时退软解，不虚报成功）。</para>
/// <para><b>Apple（iOS / Mac Catalyst）</b>：<c>AddApple()</c> 提供 AVAssetReader 解封装与
/// VideoToolbox / AudioConverter 解码；<c>AddMauiVideoRenderer()</c> 在 Apple 上注册 Metal 渲染器
/// （CAMetalLayer 上屏）与 IOSurface 零拷贝生产者，解码帧经 <c>IGpuFrameProducer</c> 导入为 MTLTexture
/// 后由渲染器直接采样提交。iOS 用 RemoteIO AudioUnit（<c>AddAvAudioEngineOutput</c>），
/// Mac Catalyst 用 DefaultOutput AudioUnit（<c>AddCoreAudioOutput</c>）。</para>
/// <para><b>音频输出按平台选</b>：Windows 用静默输出；Android 用 OpenSL ES；Apple 用真实
/// AudioUnit 输出（iOS RemoteIO / Mac Catalyst DefaultOutput）。</para>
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
        // 真机用户版 ROM 可能隐藏应用 logcat：内存日志汇把告警同步到状态栏（见 ProbeLogSink）。
        builder.Logging.AddProvider(new ProbeLogSink());
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
#endif

        MediaBuilder media = builder.Services.AddLingFanMedia();

#if WINDOWS
        media
            .AddMediaFoundation()
            .AddFFmpeg(o =>
        {
            o.FFmpegLibraryPath = AppContext.BaseDirectory;
            o.LogLevel = 16; // AV_LOG_ERROR：探针只关心错误，避免刷屏
            o.HardwareAcceleration = true;
        });

        media.AddD3D11Renderer();
#elif ANDROID
        media.AddMediaCodec(o =>
        {
            // 必须显式开启：否则解码器只产出系统内存帧，GLES 侧拿不到 AHardwareBuffer，
            // 零拷贝链路根本不会启动（表现为能播但走 CPU 上传）。
            o.EnableHardwareZeroCopy = true;
        });

        media.AddOpenGLESRenderer();
#elif IOS || MACCATALYST
        media.AddApple();
#endif

        media.AddMauiVideoRenderer();
#if ANDROID
        media.AddOpenSlesOutput();
#elif IOS
        media.AddAvAudioEngineOutput();
#elif MACCATALYST
        media.AddCoreAudioOutput();
#else
        media.AddSilentAudioOutput();
#endif

        return builder.Build();
    }
}
