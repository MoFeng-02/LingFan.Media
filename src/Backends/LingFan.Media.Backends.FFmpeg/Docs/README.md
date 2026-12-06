# LingFan.Media.Backends.FFmpeg

The FFmpeg backend: demuxing, video decoding, audio decoding, and subtitle decoding through libav*. It is the portable engine — the one that works on every platform the library supports.

## What it is

Registering this package gives you a complete decode stack built on FFmpeg:

- Demuxer for the container formats FFmpeg understands.
- Video decoder, with optional hardware acceleration — D3D11VA on Windows, VAAPI on Linux, and the platform equivalents where available.
- Audio decoder.
- Subtitle decoder.

Hardware decode is requested per session; when the GPU device or the platform interop is unavailable, the decoder falls back to software and keeps playing.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg(options =>
        {
            options.HardwareAcceleration = true;
            options.LogLevel = 16;          // AV_LOG_DEBUG and above is noisy; 16 is AV_LOG_ERROR
            options.EnableMultiThread = true;
        })
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

On Linux, add VAAPI support so hardware decode can export frames as `dma_buf` for zero-copy:

```csharp
if (OperatingSystem.IsLinux())
{
    services.AddVaApi();
}
```

`AddFFmpeg()` and the renderer registration can be written in either order — the decoder resolves the GPU context from the container when a session opens, not when it is registered.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `HardwareAcceleration` | `true` | Request hardware decode; falls back to software when unavailable. |
| `FFmpegLibraryPath` | `null` | Explicit path to the native libav libraries. |
| `LogLevel` | `16` | FFmpeg log verbosity. |
| `EnableMultiThread` | `true` | Allow FFmpeg's internal threading. |
| `ThreadCount` | `0` | Thread count; `0` lets FFmpeg decide. |

## Design notes

- **Zero-copy when it can be.** With a registered `IGpuDeviceContext`, hardware frames stay on the GPU and reach the renderer without a system-memory round trip. Without one, decode still works and frames are copied to CPU.
- **Fallback is reported, not silent.** When hardware decode cannot initialize, a warning is logged and the session continues in software.
- **AOT compatible.** Source-generated P/Invoke throughout; no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the zero-copy matrix per platform.
