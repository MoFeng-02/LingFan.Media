# LingFan.Media.Platforms.Linux

Linux platform services and the VA-API `dma_buf` export that the FFmpeg backend uses for zero-copy hardware decoding.

## What it is

- `LinuxPlatformServices` — Linux implementation of `IPlatformServices`.
- `AddVaApi()` — registers `IVaApiExport` to `VaApiInterop`, so the FFmpeg VA-API decoder can export VA surfaces as `dma_buf` descriptors for GL/Vulkan import.

## How to use it

```csharp
services.AddLingFanMedia().AddFFmpeg();

if (OperatingSystem.IsLinux())
{
    services.AddVaApi();
}
```

`libva` (`libva.so.2`) must be deployed with the application. Surfaces are exported with `vaExportSurfaceHandle` in `DRM_PRIME_2` mode after a `vaSyncSurface` fence.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
