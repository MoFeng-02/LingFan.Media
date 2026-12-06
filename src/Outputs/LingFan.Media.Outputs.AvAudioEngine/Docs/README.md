# LingFan.Media.Outputs.AvAudioEngine

The iOS audio output, built on AVAudioEngine driving a RemoteIO AudioUnit.

## What it is

`AddAvAudioEngineOutput()` registers an `IAudioOutputFactory` that writes `AudioFrame` PCM into an AVAudioEngine graph. The RemoteIO subtype lets the session keep playing when the screen locks, provided the app declares the matching background mode.

The low-level engine lives in `LingFan.Media.Outputs.AppleAudioUnit` and is reused here rather than duplicated.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddApple()
        .AddMetalRenderer()
        .AddAvAudioEngineOutput();
```

## Design notes

- **iOS only.** Registration throws `PlatformNotSupportedException` on other platforms.
- **The namespace is `LingFan.Media.Outputs.AVAudioEngine`** — capital letters, unlike the assembly name.
- **Apple support is on hold.** The implementation exists but has not been validated on real hardware.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
