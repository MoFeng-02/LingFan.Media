# AvaloniaTools

Demonstration and verification host for `LingFan.Media.UI.Avalonia`.

- `LingFan.Media.AvaloniaTools/LingFan.Media.AvaloniaTools` is the shared desktop UI (XAML, view models, bundled sample extraction).
- `LingFan.Media.AvaloniaTools.Desktop` is the desktop head (Windows, macOS, Linux).
- `LingFan.Media.AvaloniaTools.iOS` is a self-contained iOS head with a small C# page that hosts `VideoView` and auto-plays the bundled sample. It references only the Apple/Metal/CPU chain, so the iOS native link does not pull the desktop Vulkan P/Invoke surface.
- `LingFan.Media.AvaloniaTools.Android` and `.Browser` remain the existing mobile/browser heads.

## Apple registrations

The desktop head registers `AddApple()` + `AddMetalRenderer()` + `AddCompositionRenderer()` + `AddSkiaPresenter()` on macOS; the iOS head registers the same chain plus `AddAvAudioEngineOutput()`.

- On macOS the Avalonia Metal compositor supports `IOSurfaceRef`; `CompositionVideoRenderer` imports the Metal shared surface with timeline semaphores (`MTLSharedEvent` values).
- On iOS, when the Avalonia backend does not expose `ICompositionGpuInterop`, the composition renderer becomes unhealthy and `VideoView` falls back to the CPU Skia renderer; the app still displays video.

## Auto-play

Set `LINGFAN_AVALONIA_AUTOPLAY=1` on desktop to open the bundled sample after startup. The iOS head always auto-plays `Video/sample.mp4` from its app bundle.

```bash
# macOS desktop
LINGFAN_AVALONIA_AUTOPLAY=1 dotnet run --project src/Tools/AvaloniaTools/LingFan.Media.AvaloniaTools/LingFan.Media.AvaloniaTools.Desktop/LingFan.Media.AvaloniaTools.Desktop.csproj -c Debug

# iOS simulator build (requires the iOS workload)
dotnet build src/Tools/AvaloniaTools/LingFan.Media.AvaloniaTools/LingFan.Media.AvaloniaTools.iOS/LingFan.Media.AvaloniaTools.iOS.csproj -c Debug -f net10.0-ios -r iossimulator-x64 -p:NuGetAudit=false
```
