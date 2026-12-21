# LingFan.Media.UI.Avalonia

Avalonia UI integration: a `VideoView` control, companion controls, and the renderer factories that put decoded frames on screen — GPU composition first, CPU as the final fallback.

## What it is

Three registration calls, each for a different level of integration:

| Call | What you get |
| --- | --- |
| `AddAvaloniaControls()` | Registers nothing. The controls are plain Avalonia types; styles come from your `App.axaml`. |
| `AddSkiaPresenter()` | The CPU path: frames go through Skia into an Avalonia bitmap. Works everywhere, no GPU interop. |
| `AddCompositionRenderer()` | The GPU path: video surfaces are handed to Avalonia's compositor, so no airspace hole and no CPU copy. |

`AddCompositionRenderer()` requires a GPU renderer to be registered first (`AddD3D11Renderer()`, `AddVulkanRenderer()`, `AddMetalRenderer()`, …), because it consumes the shared GPU surface source factory that renderer publishes.

## How to use it

CPU path — the simplest thing that works:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddAvaloniaControls()
        .AddSkiaPresenter();
```

GPU path — composited by Avalonia itself, no hole:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddAvaloniaControls()
        .AddCompositionRenderer()
        .AddSkiaPresenter();     // keeps the CPU fallback in the chain
```

On macOS and iOS the composited GPU path uses the Apple backend and Metal shared surfaces:

```csharp
services.AddLingFanMedia()
        .AddApple()
        .AddMetalRenderer()
        .AddAvaloniaControls()
        .AddCompositionRenderer()
        .AddSkiaPresenter();
```

`AddMetalRenderer()` publishes the shared `MTLDevice` and registers `MetalSharedSurfaceSourceFactory`. The source converts each hardware frame into a BGRA8 `IOSurface` and exposes it as `SharedGpuHandleKind.IOSurfaceRef`; per-frame `MTLSharedEvent` timeline values drive Avalonia's `UpdateWithTimelineSemaphoresAsync` so the Skia Metal compositor waits for the producing command to finish and can signal consumption. The CPU Skia presenter remains the final fallback, including when the compositor backend lacks Metal external-object support.

On iOS, some Avalonia 12 backends return `null` from `TryGetCompositionGpuInterop()`. In that case `CompositionVideoRenderer` marks itself unhealthy and the `VideoView` chain falls back to `SkiaVideoRenderer`, which displays via Avalonia's Skia surface. Hardware decoding may still produce GPU frames; the Skia fallback reads them back to a bitmap. Use the composition path when `ICompositionGpuInterop` is available.

On Linux X11, configure Avalonia's renderer to use Vulkan as well when the composition path is backed by `AddVulkanRenderer()`. Avalonia defaults to GLX there and imports the Vulkan-exported shared surface through `GL_EXT_semaphore`; with some Mesa DRI3 setups that cross-API handshake can stall the compositor thread. Selecting Vulkan first keeps the producer and the compositor on the same API, with GLX and software kept as fallbacks:

```csharp
AppBuilder.Configure<App>()
    .UsePlatformDetect()
    .With(new X11PlatformOptions
    {
        RenderingMode = new[]
        {
            X11RenderingMode.Vulkan,
            X11RenderingMode.Glx,
            X11RenderingMode.Software,
        },
    });
```

`X11PlatformOptions` and `X11RenderingMode` are in the `Avalonia` namespace (`Avalonia.X11` assembly). When the types are not visible through `Avalonia.Desktop` alone, add a direct `Avalonia.X11` package reference to the desktop host project.

Then in XAML:

```xml
<Window xmlns:media="https://github.com/MoFeng-02/LingFan.Media">
    <media:VideoView x:Name="Video" />
</Window>
```

The package maps its CLR namespace to that URI, so one declaration covers every control it ships. `using:LingFan.Media.UI.Avalonia` and `clr-namespace:` keep working — the mapping is additive.

The control resolves its renderers from DI, so hand it the service provider, and bind a player only **after** it is open — the property-changed callback is a synchronous `void` and cannot await:

```csharp
Video.Services = provider;

var player = factory.Create();
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
Video.Player = player;
await player.PlayAsync();
```

Release with `await Video.DisposePlayerAsync()`.

### Control members

| Member | Type | Default |
| --- | --- | --- |
| `Player` | `IMediaPlayer?` | `null` |
| `RendererType` | `Type?` | `null` — matched against the factory type name, tried first |
| `AspectRatioMode` | `AspectRatioMode` | `Uniform` |
| `Stretch` | `Stretch` | `Uniform` |
| `IsLoading` | `bool` | `false` — read-only |
| `Services` | `IServiceProvider?` | `null` |
| `PlayerChanged` / `FrameRendered` | events | — |

### Companion controls

`MediaControl` (play/pause, seek, volume, time, fullscreen), `AudioVisualizer`, `ProgressBar`, `TimeDisplay` and `VolumeSlider` ship with the package, plus the `MediaStateToBrushConverter` and `TimeSpanToStringConverter` value converters.

They are templated controls and the package does not merge its styles into your application. Merge the shipped dictionary yourself, otherwise they render nothing:

```xml
<Application.Styles>
    <FluentTheme />
    <StyleInclude Source="avares://LingFan.Media.UI.Avalonia/Assets/MediaControlStyles.axaml" />
</Application.Styles>
```

## Design notes

- **`AddAvaloniaControls()` is intentionally empty.** Controls are plain classes with no factory to register. The call exists so the call site reads uniformly and a future registration has a home.
- **The fallback chain is rebuilt by the control, not by the factories.** It takes every registered renderer factory in registration order, removes the Skia factory, moves a factory matching `RendererType` to the front, then appends Skia at the end. Registration order is priority; Skia is always the final fallback.
- **A renderer that needs a window pointer can never attach inside a control.** The control reports `RenderHandleType.None` and returns itself rather than an `IntPtr` as its native handle, so swap-chain renderers lose by design and the chain moves on.
- **Android-only direct Skia GPU drawing.** `SkiaGpuVideoRendererFactory` and its host surface presenters (`SkiaVulkanImagePresenter`, `SkiaGlTexturePresenter`) are registered only on Android, where the composition backend cannot import the same-device `VkImage` descriptor. Other platforms fall from Composition directly to the CPU Skia fallback.
- **Metal uses timeline semaphores.** The Skia Metal external-object path only implements `SnapshotWithTimelineSemaphores`; `SharedGpuSemaphorePair` carries optional `WaitValue` / `SignalValue` for that path while existing binary semaphore backends keep using `UpdateWithSemaphoresAsync`.
- **A renderer may report itself unhealthy at runtime.** The control then blacklists that factory and rebuilds the chain on the UI thread.
- **Without `Services` the control still shows video.** It falls straight back to the built-in CPU renderer; injecting the container is the only way to reach the GPU paths.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Avalonia zero-copy notes.
