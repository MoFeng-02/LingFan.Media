# LingFan.Media.Platforms.MacOS

macOS implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions`.

## What it is

- `MacPlatformServices` — macOS platform identity and capability flags. `SupportsHardwareDecode` and `SupportsGPUInterop` report the wired Apple VideoToolbox decode path and the IOSurface-to-Metal interop path.
- `IOSurfaceInterop` — placeholder for the IOSurface bridge; every member throws `NotSupportedException`.

## Design notes

- **Real Apple interop lives elsewhere.** VideoToolbox, IOSurface and Metal bindings used by shipping code are in `LingFan.Media.Apple.Shared`, `LingFan.Media.Backends.Apple` and `LingFan.Media.Renderers.Metal`. This package only carries the platform-service surface.
- **Capability queries only.** The flags describe the backend and interop paths wired elsewhere; this interface does not create decoder or GPU instances. Per-session hardware decode is reported by the decoder.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
