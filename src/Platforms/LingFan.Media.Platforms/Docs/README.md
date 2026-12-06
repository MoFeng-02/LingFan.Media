# LingFan.Media.Platforms

Platform abstraction services: hardware decode capability, GPU context access, and windowing interop, resolved per operating system.

## What it is

`IPlatformServices` is the single seam between the portable core and platform-specific facilities. There is one implementation per OS — Windows, Linux, macOS, Android, iOS — and `PlatformDetector` picks the right one at registration time.

The package also carries the interop shims that platform code needs:

- `VaApiInterop` / `IVaApiExport` — VAAPI device export on Linux.
- `IOSurfaceInterop` — `IOSurface` creation on Apple platforms.
- `SurfaceViewInterop` / `TextureViewInterop` — Android surface handling.

`AddVaApi()` registers VAAPI support on Linux, which is what lets the FFmpeg backend export `dma_buf` for zero-copy.

## How to use it

Usually you do not register this package directly — `AddLingFanMedia()` calls `ApplyPlatformRegistrar()` for you. The one call you do make explicitly is VAAPI:

```csharp
services.AddLingFanMedia().AddFFmpeg();

if (OperatingSystem.IsLinux())
{
    services.AddVaApi();
}
```

## Design notes

- **Two methods are intentionally unimplemented on Windows.** Hardware decode and GPU context access on Windows are provided by the FFmpeg + D3D11VA path and by `D3D11RendererFactory` respectively, not through `IPlatformServices`. Those members throw with a message pointing at the real path rather than pretending to work.
- **Per-OS implementations, no `#if` in shared code.** Platform differences live in one class per platform; the portable layer only sees the interface.
- **AOT compatible.** `[LibraryImport]`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
