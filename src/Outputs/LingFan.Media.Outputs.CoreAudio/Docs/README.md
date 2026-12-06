# LingFan.Media.Outputs.CoreAudio

The macOS audio output, built on the Core Audio AudioQueue / AudioUnit stack.

## What it is

`AddCoreAudioOutput()` registers an `IAudioOutputFactory` that writes `AudioFrame` PCM to the default output device through an AudioUnit of the default-output subtype. The low-level engine lives in `LingFan.Media.Outputs.AppleAudioUnit` and is reused here rather than duplicated.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddApple()
        .AddMetalRenderer()
        .AddCoreAudioOutput();
```

## Design notes

- **macOS only.** Registration throws `PlatformNotSupportedException` on other platforms.
- **iOS uses a different package.** On iOS, `AddAvAudioEngineOutput()` is the right choice; it drives a RemoteIO AudioUnit instead of the default-output unit.
- **Apple support is on hold.** The implementation exists but has not been validated on real hardware.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
