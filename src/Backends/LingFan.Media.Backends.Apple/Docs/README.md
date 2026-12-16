# LingFan.Media.Backends.Apple

The Apple-native backend: AVAssetReader for demuxing and VideoToolbox for decoding, with optional IOSurface zero-copy.

## What it is

On macOS and iOS this package provides the platform decode path, so no third-party engine is required:

- Demuxer via `AVAssetReader`.
- Video decoder via VideoToolbox.
- Audio decoder.

Decoded frames can be exported as `IOSurface` / `CVPixelBuffer`, which a Metal renderer samples directly.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddApple(options =>
        {
            options.EnableVideoToolboxZeroCopy = true;
        })
        .AddMetalRenderer()
        .AddAvAudioEngineOutput();   // iOS; use AddCoreAudioOutput() on macOS
```

Registration itself performs no platform check, so the call is safe in shared code; the platform check happens when a session opens. For cross-platform builds, pair it with `AddFFmpeg()` as the fallback.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `EnableVideoToolboxZeroCopy` | `true` | Export decoded frames as `IOSurface` for direct GPU sampling. |

## Design notes

- **Apple support is on hold.** The implementation exists but has not been validated on real hardware. Treat macOS and iOS as unverified for now.
- **Hardware decode with automatic software fallback.** Hardware-decoded frames delivered as GPU textures are checked for an all-zero luma plane before delivery. On a virtualized GPU where the hardware decoder intermittently produces such empty frames, the frame is dropped and the session switches to software decoding by replaying the current GOP from its keyframe. `IVideoDecoder.IsHardwareAccelerated` reports `false` for a session after it has fallen back.
- **Zero-copy through `IGpuFrameProducer`.** The backend hands surfaces to a renderer-side producer through a neutral contract, so the backend never references a renderer assembly.
- **AOT compatible.** Objective-C interop is explicit, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
