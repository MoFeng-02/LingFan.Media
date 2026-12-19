# LingFan.Media.Platforms.Android

Android implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions` and the `ANativeWindow` interop helpers used by Android hosts.

## What it is

- `AndroidPlatformServices` — Android platform identity and capability flags.
- `TextureViewInterop` — converts a Java `Surface` to an `ANativeWindow*` through JNI and exposes `Release` / `SetBuffersGeometry` helpers.
- `SurfaceViewInterop` — an instance wrapper over the same NDK window operations (`Attach`, `Detach`, `SetBuffersGeometry`).

## Design notes

- **Pure `net10.0` with NDK bindings.** The helpers take raw `JNIEnv*` / `jobject` handles, so this package needs no Android workload. Extract those handles in the Android host project.
- **Factory seams are placeholders.** `CreateHardwareDecoder` and `GetGPUContext` throw. Hardware decoding and zero-copy frames come from `LingFan.Media.Backends.MediaCodec` (`net10.0-android`).

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
