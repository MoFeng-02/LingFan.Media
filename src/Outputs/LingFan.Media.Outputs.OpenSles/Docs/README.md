# LingFan.Media.Outputs.OpenSles

The Android audio output for older devices, built on OpenSL ES. The fallback when AAudio is unavailable.

## What it is

`AddOpenSlesOutput()` registers an `IAudioOutputFactory` that streams `AudioFrame` PCM through an OpenSL ES audio player object. It exists to cover Android versions before API 27, where AAudio does not exist.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddMediaCodec()
        .AddOpenGLESRenderer()
        .AddOpenSlesOutput();
```

Prefer `AddAAudioOutput()` where the API level allows it, and keep this one as the older-device path.

## Design notes

- **Android only.** Registration throws `PlatformNotSupportedException` on other platforms.
- **The namespace is `LingFan.Media.Outputs.OpenSLES`** — capital letters, unlike the assembly name.
- **AOT compatible.** Explicit JNI, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android validation status.
