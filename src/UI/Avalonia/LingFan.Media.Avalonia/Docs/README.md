# LingFan.Media.Avalonia

Avalonia UI integration: a `VideoView` control, a Skia presenter, and a GPU-composition renderer that keeps video frames on the GPU all the way to the screen.

## What it is

Three registration paths, each for a different level of integration:

| Call | What you get |
| --- | --- |
| `AddAvaloniaControls()` | Registers nothing. The controls (`VideoView`, `ProgressBar`, `TimeDisplay`, `VolumeSlider`, `MediaControl`, `AudioVisualizer`) are created directly; styles come from your `App.axaml`. |
| `AddSkiaPresenter()` | A CPU-frame path: frames go through Skia into an Avalonia bitmap. Works everywhere, no GPU interop. |
| `AddCompositionRenderer()` | The zero-copy path: video textures are handed to Avalonia's compositor as shared GPU surfaces, so no airspace hole and no CPU copy. |

`AddCompositionRenderer()` requires a renderer to be registered first (`AddD3D11Renderer()`, `AddVulkanRenderer()`, …), because it needs an `ISharedGpuSurfaceSourceFactory`.

## How to use it

CPU path — the simplest thing that works:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddAvaloniaControls()
        .AddSkiaPresenter();
```

Zero-copy path — no airspace, composited by Avalonia itself:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddAvaloniaControls()
        .AddCompositionRenderer();
```

Then in XAML:

```xml
<Window xmlns:media="using:LingFan.Media.Avalonia">
    <media:VideoView x:Name="Video" />
</Window>
```

## Design notes

- **`AddAvaloniaControls()` is intentionally empty.** Controls are plain classes; there is no factory to register. It exists so the call site reads uniformly and so a future registration has a home.
- **The Skia factory sorts last.** `SkiaVideoRendererFactory` puts itself at the end of the renderer fallback chain, so a GPU renderer always wins when one is registered.
- **Two host surface presenters.** `SkiaVulkanImagePresenter` and `SkiaGlTexturePresenter` are both registered; the right one is selected from the surface the compositor hands over.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Avalonia zero-copy notes.
