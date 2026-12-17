using System;
using Avalonia;

namespace LingFan.Media.AvaloniaTools.Desktop;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

        // Linux：让合成器本身用 Vulkan 渲染，使「硬解导入 -> 共享表面 -> 合成器导入」全程同一 GPU API。
        // 默认是 Glx，合成器会把 Vulkan 导出的图像跨 API 导进 GL 使用；换成 Vulkan 后不再跨 API，
        // 呈现也不再走 GLX/DRI3 路径。保留 Glx/Software 作为该机不支持 Vulkan 时的回退。
        // 设置环境变量 LINGFAN_X11_RENDERING_MODE=glx|egl|software 可指定其他合成器后端作对照。
        if (OperatingSystem.IsLinux())
        {
            X11RenderingMode[] modes = Environment.GetEnvironmentVariable("LINGFAN_X11_RENDERING_MODE")?.Trim().ToLowerInvariant() switch
            {
                "glx" => new[] { X11RenderingMode.Glx, X11RenderingMode.Software },
                "egl" => new[] { X11RenderingMode.Egl, X11RenderingMode.Software },
                "software" => new[] { X11RenderingMode.Software },
                _ => new[]
                {
                    X11RenderingMode.Vulkan,
                    X11RenderingMode.Glx,
                    X11RenderingMode.Software,
                },
            };
            builder = builder.With(new X11PlatformOptions { RenderingMode = modes });
        }

        return builder;
    }
}
