# LingFan.Media.Platforms.IOS

iOS implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions`.

## What it is

`IOSPlatformServices` reports the iOS platform identity. Its factory seams and capability flags are placeholders: VideoToolbox decoding and IOSurface-to-Metal bridging are provided by `LingFan.Media.Backends.Apple` and `LingFan.Media.Renderers.Metal`, not through this contract.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
