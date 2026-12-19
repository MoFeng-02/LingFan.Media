# LingFan.Media.Platforms.MacOS

macOS implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions`.

## What it is

- `MacPlatformServices` — macOS platform identity and capability flags.
- `IOSurfaceInterop` — placeholder for the IOSurface bridge; every member throws `NotSupportedException`.

## Design notes

- **Real Apple interop lives elsewhere.** VideoToolbox, IOSurface and Metal bindings used by shipping code are in `LingFan.Media.Apple.Shared`, `LingFan.Media.Backends.Apple` and `LingFan.Media.Renderers.Metal`. This package only carries the platform-service stub surface.
- **Factory seams are placeholders.** `CreateHardwareDecoder` and `GetGPUContext` throw; capacity flags stay `false` so the contract does not claim what its factories cannot do.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
