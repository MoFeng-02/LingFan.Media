# LingFan.Media.Outputs.OHAudio

The OpenHarmony audio output, built on OHAudio (the native audio rendering NDK).

## What it is

`AddOHAudioOutput()` registers an `IAudioOutputFactory` that streams `AudioFrame` S16LE PCM through an OHAudio renderer. The renderer pulls data from a 500 ms managed ring buffer on the audio service callback thread; a write that fills the ring blocks for backpressure, and the callback pads with silence when the ring runs dry.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddOpenHarmony()
        .AddHeadlessRenderer()
        .AddOHAudioOutput();
```

`AddOHAudioOutput()` only registers the factory. The platform check runs when the output is initialized: `InitializeAsync` throws `PlatformNotSupportedException` unless `libohaudio.so` exports the OHAudio builder API.

## Design notes

- **OpenHarmony / HarmonyOS only.** Needs the OHAudio NDK (API 12 or later).
- **AOT compatible.** Explicit `LibraryImport` and an `UnmanagedCallersOnly` render callback, no reflection.
- **Software volume.** Gain is applied to S16 samples before they enter the ring buffer.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for platform validation status.
