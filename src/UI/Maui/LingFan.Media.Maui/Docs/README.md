# LingFan.Media.Maui

.NET MAUI integration: a `VideoView` handler and a platform video renderer, with zero-copy output on Windows and Android.

## What it is

Two calls, both needed:

| Call | Where | What it does |
| --- | --- | --- |
| `UseLingFanMediaVideo()` | `MauiProgram.CreateMauiApp` | Registers the `VideoViewHandler` so the MAUI control has a platform implementation. |
| `AddMauiVideoRenderer()` | your DI setup | Registers the platform video renderer: Win2D on Windows, OpenGL ES on Android. |

## How to use it

```csharp
// MauiProgram.cs
public static MauiApp CreateMauiApp()
{
    var builder = MauiApp.CreateBuilder();
    builder
        .UseMauiApp<App>()
        .UseLingFanMediaVideo();

    builder.Services.AddLingFanMedia()
            .AddFFmpeg()
            .AddMauiVideoRenderer()
            .AddWasapiOutput();

    return builder.Build();
}
```

Then in XAML:

```xml
<ContentPage xmlns:media="clr-namespace:LingFan.Media.Maui;assembly=LingFan.Media.Maui">
    <media:VideoView />
</ContentPage>
```

## Design notes

- **Windows and Android only.** `AddMauiVideoRenderer()` throws `PlatformNotSupportedException` on any other platform. This package does not pretend to support iOS or macOS yet.
- **Multi-targeted by host.** The project enables only the target frameworks the current machine has MAUI workloads for, so it builds on Windows and on macOS without requiring every workload. `EnableAndroidTargets` / `EnableAppleTargets` turn on cross-targeting explicitly.
- **AOT compatible.** No reflection; the Win2D path goes through the shared vtable helper.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the MAUI zero-copy notes.
