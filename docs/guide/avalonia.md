---
title: Avalonia Integration
sources: ["src/UI/Avalonia/LingFan.Media.UI.Avalonia/LingFan.Media.UI.Avalonia.csproj", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Extensions/AvaloniaExtensions.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Properties/XmlnsDefinitions.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/VideoView.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/VideoView.RendererChain.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/VideoView.PlayerBinding.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/MediaControl.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Controls/AudioVisualizer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Assets/MediaControlStyles.axaml", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Interfaces/IAvaloniaRenderAware.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Presenters/CompositionVideoRenderer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Presenters/SkiaGpuVideoRenderer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia/Presenters/SkiaVideoRenderer.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia.Android/Interop/AndroidVulkanAppBuilderExtensions.cs", "src/UI/Avalonia/LingFan.Media.UI.Avalonia.Android/Vulkan/VulkanSharedDeviceBootstrap.cs"]
symbols: ["VideoView", "MediaControl", "AudioVisualizer", "ProgressBar", "TimeDisplay", "VolumeSlider", "SeekEventArgs", "IAvaloniaRenderAware", "IVideoRendererFactory", "IVideoRenderer", "IVideoPresenterFactory", "IHostSurfacePresenter", "ISharedGpuSurfaceSource", "ISharedGpuSurfaceSourceFactory", "IGpuDeviceContext", "IMediaPlayer", "MediaBuilder", "AspectRatioMode", "RenderHandleType", "IRenderTarget", "IRendererHealth", "CompositionVideoRenderer", "SkiaGpuVideoRenderer", "SkiaVideoRenderer", "IVulkanSharedDeviceProvider", "VulkanSharedDeviceBootstrap"]
lang: en
---

# Avalonia Integration

`LingFan.Media.UI.Avalonia` is the optional presentation layer: a `VideoView`
control, companion controls, and the renderer factories that put decoded
frames on screen. The core library knows nothing about Avalonia — this package
depends on the core, never the reverse.

A companion package, `LingFan.Media.UI.Avalonia.Android`, carries the Android
Vulkan bootstrap. It is covered in the Android section below.

## Register

All three registration methods hang off `MediaBuilder`:

| Call | What it registers |
| --- | --- |
| `AddAvaloniaControls()` | Nothing yet — the controls are plain Avalonia types. Styles are merged by the host. |
| `AddSkiaPresenter()` | The CPU presenter factory and the `SkiaVideoRendererFactory`. |
| `AddCompositionRenderer()` | The hole-free GPU composition renderer, the same-device Skia GPU renderer, and the host surface presenters. |

```csharp
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.UI.Avalonia;            // AddAvaloniaControls, AddSkiaPresenter, AddCompositionRenderer
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Outputs.Wasapi;      // AddWasapiOutput

services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()          // publishes the shared GPU surface source
        .AddWasapiOutput()
        .AddAvaloniaControls()
        .AddCompositionRenderer()    // needs the shared surface source registered first
        .AddSkiaPresenter();         // CPU fallback, always last in the chain
```

`AddCompositionRenderer()` needs a shared surface source factory to exist
already — that is what `AddD3D11Renderer()` (or another GPU backend)
publishes. Without it the composition renderer cannot attach and the control
falls back to Skia.

## Use the control

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:media="https://github.com/MoFeng-02/LingFan.Media">
    <media:VideoView x:Name="Video" AspectRatioMode="Uniform" />
</UserControl>
```

The package maps its CLR namespace to that URI, so one declaration covers every
control it ships. `using:LingFan.Media.UI.Avalonia` and `clr-namespace:` keep
working — the mapping is additive.

| Member | Type | Default | Notes |
| --- | --- | --- | --- |
| `Player` | `IMediaPlayer?` | `null` | Styled property. |
| `RendererType` | `Type?` | `null` | Matched against the factory type name; the match is tried first. |
| `AspectRatioMode` | `AspectRatioMode` | `Uniform` | Fill / letterbox / crop. |
| `Stretch` | `Stretch` | `Uniform` | Avalonia stretch mode. |
| `IsLoading` | `bool` | `false` | Read-only; driven by player state. |
| `Services` | `IServiceProvider?` | `null` | Plain CLR property, not bindable. |
| `PlayerChanged` | event | — | Raised when `Player` changes. |
| `FrameRendered` | event | — | Raised after a frame has been rendered. |
| `DisposePlayerAsync()` | `ValueTask` | — | Releases the player and the renderer; awaitable. |

Assign `Services` so the control can resolve the registered renderer
factories, and bind a player only **after** it is open — the property-changed
callback is a synchronous `void` and cannot await:

```csharp
Video.Services = provider;

var player = factory.Create();
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
Video.Player = player;
await player.PlayAsync();
```

Unlike the MAUI control, a `VideoView` with no `Services` assigned does not go
blank: it falls straight back to the built-in CPU renderer so video always
appears. Injecting the container is still the only way to reach the GPU paths.

## Companion controls

`MediaControl` is a templated control wrapping play/pause, seek, volume,
time and fullscreen. `AudioVisualizer`, `ProgressBar`, `TimeDisplay` and
`VolumeSlider` are available separately.

These are templated controls, and the package does not merge its styles into
your application. Merge the shipped resource dictionary yourself, otherwise
the controls have no template and render nothing:

```xml
<Application.Styles>
    <FluentTheme />
    <StyleInclude Source="avares://LingFan.Media.UI.Avalonia/Assets/MediaControlStyles.axaml" />
</Application.Styles>
```

Two value converters ship with the package: `MediaStateToBrushConverter`
maps a player state to a brush, and `TimeSpanToStringConverter` formats a
position or duration.

## Renderer fallback chain

The control takes every registered `IVideoRendererFactory` in registration
order, then:

1. removes the Skia factory from the list, wherever it was registered;
2. moves the factory matching `RendererType` to the front, if one is set;
3. appends the Skia factory at the end, so a CPU path is always the final
   fallback;
4. tries `Create()` + `Attach(this)` on each in turn — any exception means
   "this renderer cannot work here" and the next one is tried.

What this means in practice: the control reports `RenderHandleType.None` and
returns itself rather than an `IntPtr` as its native handle, so a renderer
that needs a window pointer or swap chain can never attach inside the
control. That is the chain working as designed, not a failure.

The two GPU renderers that do work inside a control are:

- **`CompositionVideoRenderer`** — the compositor imports a shared GPU surface
  and composes it as a child visual of the control. No exclusive window, no
  hole. Its attach step is lightweight; the surface import is resolved
  asynchronously afterwards, and a failed import marks the renderer unhealthy
  so the control rebuilds the chain.
- **`SkiaGpuVideoRenderer`** — samples a shared surface on the same device
  through a Skia draw operation. It takes over where the compositor cannot
  import the handle type the decoder produced.

A renderer can also report itself unhealthy at runtime through
`IRendererHealth`; the control then blacklists that factory and rebuilds the
chain on the UI thread.

## Android

`LingFan.Media.UI.Avalonia.Android` makes the compositor and the video pipeline
share one Vulkan device, which is what the zero-copy path depends on.

Call the bootstrap on the app builder, before Avalonia initialises:

```csharp
AppBuilder.Configure<App>()
          .UseAndroid()
          .UseLingFanMediaAndroidVulkan()
          .UseSkia();
```

That call creates the shared Vulkan instance and device, hands it to the
compositor through the custom shared device option, and sets the Android
rendering mode to Vulkan first with EGL and software behind it.

Register the shared device provider and the renderer, then hand the same device
to the renderer factory before it creates anything:

```csharp
services.AddSingleton<IVulkanSharedDeviceProvider>(VulkanSharedDeviceBootstrap.Instance);

services.AddLingFanMedia()
        .AddMediaCodec(o => o.EnableHardwareZeroCopy = true)
        .AddVulkanRenderer()
        .AddAAudioOutput()
        .AddAvaloniaControls()
        .AddCompositionRenderer()
        .AddSkiaPresenter();

var provider = services.BuildServiceProvider();

// Must run before the renderer is first used, otherwise the factory throws.
var shared = provider.GetRequiredService<IVulkanSharedDeviceProvider>().GetSharedDevice();
provider.GetRequiredService<VulkanRendererFactory>()
        .UseExternalDevice(shared.InstanceHandle, shared.PhysicalDeviceHandle,
                           shared.DeviceHandle, shared.GraphicsQueueFamilyIndex);
```

Creating the shared device can fail on a device without a usable Vulkan
implementation — it throws rather than degrading silently. Wrap the bootstrap
call if you want to keep the EGL and software fallbacks alive. Device-loss
recovery is not implemented on the shared adapter, and when the hardware
buffer extensions are missing the zero-copy path is unavailable.

## Troubleshooting

| Symptom | Where to look |
| --- | --- |
| Video plays, nothing drawn | Frames only reach the control once both a player and a renderer are attached; a frame arriving before that is skipped with a warning. |
| Companion controls render nothing | The shipped resource dictionary was not merged into the application styles. |
| GPU path never engaged | `Services` was never assigned, so the control used the built-in CPU renderer. |
| Compositor cannot import the decoder surface | The handle types the compositor reports do not cover what the decoder produced. On Android this typically means the app is running the EGL rendering backend instead of Vulkan. |
| GPU renderer stalls or never draws | The render loop diagnostics log a stall marker when the draw callback stops producing frames. |
| Video is covered by an opaque background | The composition path draws as a child visual; an opaque parent behind the control will hide it. Keep the container background transparent. |

There is no environment-variable switch in this layer. Diagnostics come from
log prefixes — the control logs under a `VIDEOVIEW` prefix, the GPU presenter
under `SKIA-GPU` with a stall marker, and the CPU conversion path under
`SKIA-CONVERT`.

## Related

- [Architecture](/guide/architecture) — frame routing and session isolation.
- [Platform Support](/guide/platforms) — the per-platform support matrix.
- [Async & Sync Discipline](/guide/async-sync) — why the player property must
  be assigned after opening.
- [MAUI Integration](/guide/maui) — the other UI host package.
