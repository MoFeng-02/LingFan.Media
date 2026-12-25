# LingFan.Media.Backends.MediaCodec

The Android-native backend, built on `MediaExtractor` and `MediaCodec`. Hardware decoding with optional AHardwareBuffer zero-copy presentation.

## What it is

On Android this is the path that uses the platform codecs, so no FFmpeg binary is needed:

- Demuxer via `MediaExtractor`.
- Video decoder via `MediaCodec`, optionally producing `AHardwareBuffer` frames that a GLES or Skia renderer can sample directly.
- Audio decoder via `MediaCodec`.
- `AndroidAhbRgbaBridge` (`Bridge/`) — decode-side GLES/EGL glue: renders the codec's OES external texture into an RGBA `AHardwareBuffer` on a dedicated GL thread.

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
| `EnableHardwareZeroCopy` | `true` | Keep decoded frames as `AHardwareBuffer` and present them without a CPU copy. Set `false` (or `LFM_ANDROID_ZERO_COPY=0`) to force CPU frames for diagnostics. |

## Design notes

- **AHB zero-copy needs no factory-level device.** An `EGLImage` is a display-level object, so the renderer imports the buffer using its own EGL surface display.
- **Software fallback.** When zero-copy is off or unavailable, frames are delivered as CPU buffers and everything still renders.
- **AOT compatible.** JNI calls are explicit; no reflection.
- **Graphics primitives are the P/Invoke carve-out.** Media APIs use the managed Android bindings; EGL/GLES/AHB in the bridge bind directly via `[LibraryImport]`.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android validation status.
