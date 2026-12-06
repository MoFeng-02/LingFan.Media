# LingFan.Media.Backends.MediaCodec

The Android-native backend, built on `MediaExtractor` and `MediaCodec`. Hardware decoding with optional AHardwareBuffer zero-copy presentation.

## What it is

On Android this is the path that uses the platform codecs, so no FFmpeg binary is needed:

- Demuxer via `MediaExtractor`.
- Video decoder via `MediaCodec`, optionally producing `AHardwareBuffer` frames that a GLES or Skia renderer can sample directly.
- Audio decoder via `MediaCodec`.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddMediaCodec(options =>
        {
            options.EnableHardwareZeroCopy = true;
        })
        .AddOpenGLESRenderer()
        .AddAAudioOutput();
```

This backend targets `net10.0-android` and is only usable from an Android app. For cross-platform projects, register it behind a platform check and add `AddFFmpeg()` as the fallback.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `EnableHardwareZeroCopy` | `false` | Keep decoded frames as `AHardwareBuffer` and present them without a CPU copy. |

## Design notes

- **AHB zero-copy needs no factory-level device.** An `EGLImage` is a display-level object, so the renderer imports the buffer using its own EGL surface display.
- **Software fallback.** When zero-copy is off or unavailable, frames are delivered as CPU buffers and everything still renders.
- **AOT compatible.** JNI calls are explicit; no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android validation status.
