# LingFan.Media.Formats.MP4

A pure-managed MP4 demuxer. No native library, no FFmpeg dependency.

## What it is

A demuxer backend for ISO base media files (`.mp4`, `.m4v`, `.mov`, `.m4a`) implemented entirely in managed code. It parses the box structure, exposes tracks, and hands packets to the core pipeline like any other demuxer.

Because it is registered through the same collection as native demuxers, it participates in fallback ordering: put it first and MP4 files take the managed path; put it after FFmpeg and it becomes the fallback for formats the native demuxer rejects.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddMP4Demux()   // managed MP4 path, tried first
        .AddFFmpeg()     // everything else
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

Registration order is fallback order, so calling `AddMP4Demux()` before the native backends makes the managed path the first attempt for MP4 files.

## Design notes

- **Zero native at registration.** Adding this extension loads no native library; only playback that actually uses the managed demuxer touches files.
- **Explicit rejection.** Unsupported MP4 variants are refused cleanly rather than half-parsed, which lets the fallback middleware hand the file to another backend.
- **AOT compatible.** No reflection over the box tree.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the backend matrix.
