# LingFan.Media.Outputs.Wasapi

The Windows audio output, built on WASAPI. Shared or exclusive mode, event-driven, with session categories for background playback.

## What it is

Registering this package provides:

- `IAudioOutputFactory` — creates an audio output for a session.
- `IAudioEngine` — the render engine that pulls PCM and writes it to the device.
- `WasapiOptions` — the tuning surface.

Audio arrives as `AudioFrame` and is written through an `IAudioClient`. Sample rate, channel count, and the session category are all configurable.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput(options =>
        {
            options.ExclusiveMode = false;
            options.SessionCategory = AudioClientCategory.Movie;
        });
```

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `ExclusiveMode` | `false` | Bypass the shared mixer for lower latency. |
| `BufferDuration` | `100ms` | Device buffer size. |
| `EventDrivenMode` | `true` | Use event callbacks instead of polling. |
| `SampleRate` | `44100` | Requested rate. |
| `Channels` | `2` | Requested channel count. |
| `SessionCategory` | `Movie` | WASAPI session category; affects Windows volume mixer and ducking. |
| `EnableBackgroundCapableSession` | `false` | Keep audio alive when the app is not focused. |
| `KeepEngineAnchorRunning` | `true` | Hold a silent anchor stream so the session does not tear down between files. |

## Design notes

- **Windows only.** The registration throws `PlatformNotSupportedException` elsewhere.
- **COM apartment matters.** Device and client objects are created on an STA worker; touching them from an arbitrary thread is what causes hangs and silent failures.
- **AOT compatible.** COM interop goes through the shared vtable helper, no `ComImport`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the audio backend matrix.
