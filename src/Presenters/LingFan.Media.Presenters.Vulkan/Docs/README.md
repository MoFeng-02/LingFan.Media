# LingFan.Media.Presenters.Vulkan

The Vulkan GPU presenter for windowed video output.

## What it is

`VulkanGpuPresenter` implements `IGpuPresenter` over the Vulkan renderer: it attaches the renderer to a window surface and presents decoded frames through the renderer's swap chain. `AddVulkanPresenter()` registers `VulkanGpuPresenterFactory` together with the Vulkan renderer factory, its `IGpuDeviceContext` and frame producer; registering the renderer separately is harmless.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddVulkanPresenter()
        .AddOpenALOutput();
```

The presenter consumes an `IRenderTarget` whose handle is a pointer (for example an `HWND` on Windows or an `ANativeWindow*` on Android). Resolve the native handle in the host.

## Design notes

- **Shared device.** The presenter reuses the renderer's cached device and renderer instance.
- **Resize keeps handle shape.** Resizing wraps the original target with `ResizedRenderTarget` from `LingFan.Media.Presenters.Shared` instead of re-packaging it as a pointer.
- **AOT compatible.** Factory delegates are explicit; no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported windowing systems.
