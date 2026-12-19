# LingFan.Media.Platforms.OpenHarmony

OpenHarmony implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions`.

## What it is

`OpenHarmonyPlatformServices` reports the OpenHarmony platform identity and hardware-decode capability. The real AVSource / AVDemuxer / AVCodec implementation is in `LingFan.Media.Backends.OpenHarmony`; this package only carries the platform-service surface. NativeAOT builds report OpenHarmony as Linux; `PlatformDetector.IsOpenHarmony` in `LingFan.Media.Platforms` is the runtime predicate to use, and hosts register the backend explicitly.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
