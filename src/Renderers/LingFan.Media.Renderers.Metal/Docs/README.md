# LingFan.Media.Renderers.Metal

The Metal video renderer for macOS and iOS. Samples `CVPixelBuffer` and `IOSurface` frames as Metal textures with no CPU copy.

## What it is

Registering this package provides:

- `MetalRendererFactory` — creates renderers and owns the `MTLDevice`.
- `IGpuDeviceContext` — the Metal device.
- `MetalGpuFrameProducer` — hands decoded `IOSurface` frames to the renderer as textures.
- `IGpuFrameProducer` — the neutral contract the producer is published under.
- `MetalSharedSurfaceSourceFactory` — registered by `AddMetalRenderer()` on Apple; converts hardware and software frames into BGRA8 `IOSurface` surfaces with per-frame `MTLSharedEvent` timeline semaphores for Avalonia's composition renderer.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddApple()
        .AddMetalRenderer()
        .AddAvAudioEngineOutput();   // iOS
```

## Design notes

- **The producer only registers on Apple.** On other platforms the zero-copy producer is not registered, because there is no `IOSurface` to hand over. Registration stays safe to call from shared code.
- **Zero-copy through a neutral contract.** The backend publishes surfaces through `IGpuFrameProducer`, so the decode package never references a renderer assembly.
- **Offscreen export for other hosts.** `MetalBgraSurfaceExporter` renders a frame into a fresh IOSurface-backed texture on the shared Metal device and waits for command completion before handing the surface to its consumer. AwAUI imports the surface via `GpuInteropFeature`; Avalonia imports it via `ICompositionGpuInterop` with `IOSurfaceRef` and timeline semaphores.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
