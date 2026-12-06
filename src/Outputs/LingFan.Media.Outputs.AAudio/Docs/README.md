# LingFan.Media.Outputs.AAudio

The Android audio output, built on AAudio. Low-latency streaming for API 27 and above.

## What it is

`AddAAudioOutput()` registers an `IAudioOutputFactory` that writes `AudioFrame` PCM to an AAudio stream in callback or blocking mode, depending on the device's capability.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddMediaCodec()
        .AddOpenGLESRenderer()
        .AddAAudioOutput();
```

## Design notes

- **Android only.** Registration throws `PlatformNotSupportedException` on other platforms.
- **API 27 floor.** AAudio was introduced in Android 8.1; below that, use `AddOpenSlesOutput()`.
- **AOT compatible.** JNI and P/Invoke are explicit, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android validation status.
