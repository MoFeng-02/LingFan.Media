using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using LingFan.Media.UI.Avalonia;
using LingFan.Media.Backends.Apple;
using LingFan.Media.Extensions;
using LingFan.Media.Outputs.AVAudioEngine;
using LingFan.Media.Renderers.Metal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.AvaloniaTools.iOS;

/// <summary>
/// Avalonia iOS 探针应用：只装配 Apple 后端、Metal 共享表面、Composition 与 Skia 回退。
/// </summary>
public sealed class App : global::Avalonia.Application
{
    /// <inheritdoc/>
    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder
            .AddSimpleConsole(console => console.SingleLine = true)
            .SetMinimumLevel(LogLevel.Information));

        var media = services.AddLingFanMedia()
            .AddApple(apple => apple.EnableVideoToolboxZeroCopy = true)
            .AddMetalRenderer()
            .AddAvaloniaControls()
            .AddCompositionRenderer()
            .AddSkiaPresenter();
        media.AddAvAudioEngineOutput();

        ServiceProvider provider = services.BuildServiceProvider();
        var page = new ProbePage(provider);

        if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            singleView.MainView = page;

        base.OnFrameworkInitializationCompleted();
        _ = page.AutoPlayAsync();
    }
}
