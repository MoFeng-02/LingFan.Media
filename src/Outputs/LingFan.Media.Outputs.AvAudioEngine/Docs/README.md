# LingFan.Media.Outputs.AvAudioEngine

The iOS audio output, implemented directly with the AudioToolbox RemoteIO AudioUnit.

## What it is

`AddIOSAudioUnitOutput()` registers an `IAudioOutputFactory` that writes `AudioFrame` PCM into a RemoteIO AudioUnit. The RemoteIO subtype lets the session keep playing when the screen locks, provided the app declares the matching background mode. The implementation does not create or drive an AVAudioEngine graph.

The low-level engine lives in `LingFan.Media.Outputs.AppleAudioUnit` and is reused here rather than duplicated.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddApple()
        .AddMetalRenderer()
        .AddIOSAudioUnitOutput();
```

## Design notes

- **iOS only.** Registration throws `PlatformNotSupportedException` on other platforms.
- **The namespace is `LingFan.Media.Outputs.AppleAudioUnit`.** Use `IOSAudioUnitOutput` and `IOSAudioUnitOutputFactory` for direct construction.
- **Historical names remain available.** `LingFan.Media.Outputs.AVAudioEngine.AvAudioEngineOutput` and `AddAvAudioEngineOutput()` forward to the same RemoteIO implementation for compatibility; they do not provide AVAudioEngine behavior.
- **Apple support is on hold.** The implementation exists but has not been validated on real hardware.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
