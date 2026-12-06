# LingFan.Media.Renderers.OpenGLES

The OpenGL ES 3.0 renderer for Android. The fallback path when Vulkan is not available, with AHardwareBuffer import through `EGLImage`.

## What it is

Registering this package provides:

- `OpenGLESRendererFactory` — creates renderers and owns the EGL context.
- `IGpuDeviceContext` — the GLES context.
- `IGpuFrameProducer` — hands decoded frames to the renderer.

Hardware-decoded `AHardwareBuffer` frames are imported as `EGLImage` and sampled as textures, so no CPU copy happens.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddMediaCodec(options => options.EnableHardwareZeroCopy = true)
        .AddOpenGLESRenderer()
        .AddAAudioOutput();
```

## Design notes

- **Android only.** On other platforms `Attach` throws `PlatformNotSupportedException`.
- **Display-level import.** An `EGLImage` belongs to the display, not the device, so the renderer imports the buffer with its own EGL surface display. No factory-level GPU context is required.
- **Vulkan first, GLES second.** Prefer `AddVulkanRenderer()` on Android when the device supports it.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android validation status.
