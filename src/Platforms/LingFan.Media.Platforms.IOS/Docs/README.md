# LingFan.Media.Platforms.IOS

iOS implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions`.

## What it is

`IOSPlatformServices` reports the iOS platform identity and its capability flags. `SupportsHardwareDecode` and `SupportsGPUInterop` report the wired Apple VideoToolbox decode path and the IOSurface-to-Metal interop path provided by `LingFan.Media.Backends.Apple` and `LingFan.Media.Renderers.Metal`; they are not created through this package's factory seams. `CreateHardwareDecoder` and `GetGPUContext` throw `NotSupportedException`.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
