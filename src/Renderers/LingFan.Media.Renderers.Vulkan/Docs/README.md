# LingFan.Media.Renderers.Vulkan

The Vulkan video renderer. Portable hardware presentation on Windows, Linux, and Android, including the YCbCr sampling path for hardware decode output.

## What it is

Registering this package provides:

- `VulkanRendererFactory` — creates renderers and owns the `VkDevice`.
- `IGpuDeviceContext` — the Vulkan device, physical device, and the queue family used for video.
- `IGpuFrameProducer` — hands decoded frames to the renderer without a CPU copy.
- `ISharedGpuSurfaceSourceFactory` — exposes decoded surfaces to another device.

Decoded hardware frames are sampled as `VkImage` with a YCbCr conversion, so no RGBA conversion shader is needed on the common path.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddVulkanRenderer()
        .AddOpenALOutput();
```

On Linux, hardware decode into Vulkan needs VAAPI:

```csharp
if (OperatingSystem.IsLinux())
{
    services.AddVaApi();
}
```

## Design notes

- **Device selection is explicit.** `VulkanDeviceSelector` picks a physical device that can decode and present; it prefers a discrete GPU with a video queue family.
- **One concrete singleton, several contracts.** Same rule as every renderer here: `VulkanRendererFactory` is the registered concrete type, and the contracts are derived from it.
- **`EnableAutoBackendSelection`.** When that option is on and no `DefaultVideoRenderer` is set, this registration claims the default slot.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the per-platform validation status.
