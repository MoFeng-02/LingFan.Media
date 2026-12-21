<p align="center">
  <img src="./logo/LingFan.icon.png" width="120" alt="LingFan.Media" />
</p>

<h1 align="center">LingFan.Media</h1>

<p align="center">
  <strong>灵泛 · Cross-platform media infrastructure for .NET 10</strong><br />
  <code>net10.0</code> · <code>NativeAOT</code> · <code>[LibraryImport]</code> · GPU zero-copy · <code>Apache-2.0</code>
</p>

<p align="center">
  <a href="https://www.nuget.org/packages/LingFan.Media.Abstractions"><img src="https://img.shields.io/nuget/v/LingFan.Media.Abstractions?style=flat-square&label=NuGet&color=C8372D" alt="NuGet" /></a>
  <a href="https://github.com/MoFeng-02/LingFan.Media/releases"><img src="https://img.shields.io/github/v/release/MoFeng-02/LingFan.Media?style=flat-square&label=Release&color=1F2937" alt="Release" /></a>
  <a href="https://www.nuget.org/packages/LingFan.Media.Abstractions"><img src="https://img.shields.io/nuget/dt/LingFan.Media.Abstractions?style=flat-square&label=Downloads&color=1F2937" alt="Downloads" /></a>
  <a href="https://mofeng-02.github.io/LingFan.Media/"><img src="https://img.shields.io/badge/Docs-EN%20%C2%B7%20%E4%B8%AD%E6%96%87-1F2937?style=flat-square" alt="Docs" /></a>
</p>

<p align="center"><a href="/README.zh.md">中文</a> · English</p>

> **Status:** actively developed on .NET 10, and the public API is still evolving. Releases are tag-driven — the badges and the [Releases](https://github.com/MoFeng-02/LingFan.Media/releases) page are the source of truth for the current version.

> **UI host integrations:** Avalonia, AwAUI and .NET MAUI controls, presenters and probes live in the separate [LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI) repository.

## Not a traditional media library

A traditional media library aims to be a batteries-included playback framework: its own compositor, effect chain, transcoding, remuxing and encoder, plus a set of player controls. LingFan.Media does none of that.

It does one thing: **turn a decoded frame into one contract every platform agrees on, and carry it to the screen on the GPU without a CPU round-trip.** Compositing, effects, transcoding and remuxing all live downstream, on top of that boundary, in your code.

|                                                | Traditional media library          | LingFan.Media                                                                      |
| ---------------------------------------------- | ---------------------------------- | ---------------------------------------------------------------------------------- |
| What it is                                     | A ready-to-use playback framework  | Infrastructure at the frame boundary                                               |
| Compositing / effects / transcoding / remuxing | Built in                           | Downstream; not in the library                                                     |
| Encoder                                        | Usually built in                   | None                                                                               |
| Engine                                         | One engine, painful to swap        | Backends, renderers and audio outputs are DI-registered; swapping one is one line  |
| UI                                             | Ships player controls              | No UI framework binding; the last step to the screen belongs to the host           |
| Frames                                         | Internal structures, hard to reuse | One frame channel; renderer and headless consumer are subscribers on the same path |

**Concentrate the boundary, not the processing.**

## The frame boundary

1. A decoder hands a frame over.
2. Every frame is shaped the same way (one frame contract).
3. Frames move between GPUs without copies (interop glue).
4. A renderer hands the frame to the host's compositor (render abstraction).

```text
video   IMediaSource → IMediaDemuxer → IVideoDecoder → IFrameChannel → IVideoRenderer / IFrameSink
audio   IMediaSource → IMediaDemuxer → IAudioDecoder → IAudioOutput
```

- **Video has exactly one path.** Every decoded frame flows through the same frame channel: an on-screen renderer is one subscriber, a headless consumer is another. There is no second, divergent delivery route.
- **Audio deliberately bypasses it.** Audio is the master clock, pushed by the device's own rhythm; video is paced against that clock. The asymmetry is the design, not an omission.
- **Frames are borrowed.** A subscriber gets a read-only borrow inside the callback and must copy what it needs synchronously — never `Dispose` it, never keep the reference past the return.

## Quick start

```bash
dotnet add package LingFan.Media.Extensions
dotnet add package LingFan.Media.Backends.FFmpeg
dotnet add package LingFan.Media.Renderers.D3D11
dotnet add package LingFan.Media.Outputs.Wasapi
dotnet add package LingFan.Media.Sources
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using LingFan.Media.Abstractions;        // IMediaPlayer, IMediaPlayerFactory, VideoFrame
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Outputs.Wasapi;      // AddWasapiOutput
using LingFan.Media.Sources;             // FileMediaSource

// 1. Compose the pipeline: core + backend + renderer + audio output.
var services = new ServiceCollection();
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();
var provider = services.BuildServiceProvider();

// 2. Resolve a player (the fallback factory picks a registered backend in order).
var factory = provider.GetRequiredService<IMediaPlayerFactory>();
await using var player = factory.Create();

// 3. Headless: subscribe to frames. On-screen rendering attaches a UI presenter
//    to the very same channel.
player.VideoFrameAvailable += (VideoFrame frame) =>
{
    // Read-only borrow: copy what you need inside the callback,
    // do not dispose it, do not retain the reference.
};

// 4. Open and play.
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
await player.PlayAsync();

await player.SeekAsync(TimeSpan.FromSeconds(30));
await player.StopAsync();
```

Swapping the backend is one line:

```csharp
services.AddLingFanMedia()
        .AddMediaFoundation()   // or AddFFmpeg() / AddVLCNative() / AddMediaCodec() / AddOpenHarmony()
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

With several backends registered, the factory tries them in registration order and remembers which one succeeded for a given (container, codec) pair, so the next open goes straight to it. To force one, use the `IMediaPlayerFactory.Create(...)` overload that takes an explicit backend group.

## Platforms and backends

| Platform                         | Decoding backends                                                        | Renderers                                                            | Audio outputs             | GPU zero-copy path                                                              | Status                                                        |
| -------------------------------- | ------------------------------------------------------------------------ | -------------------------------------------------------------------- | ------------------------- | ------------------------------------------------------------------------------- | ------------------------------------------------------------- |
| **Windows**                      | Media Foundation, FFmpeg, LibVLC                                         | D3D11, Vulkan, OpenGL                                                | WASAPI                    | D3D11VA / DXVA → DXGI texture → imported by the renderer (10-bit P010 included) | Validated                                                     |
| **Linux**                        | FFmpeg (VAAPI hardware decode), LibVLC (implemented, pending validation) | Vulkan, OpenGL                                                       | OpenAL                    | VAAPI → dma-buf → Vulkan (NV12 / P010)                                          | Validated                                                     |
| **Android**                      | MediaCodec (`c2` hardware preferred)                                     | Skia GPU (via GLES / EGL bridge)                                     | OpenSL ES, AAudio         | Surface → AHardwareBuffer → same-device sampling                                | Validated on device                                           |
| **macOS**                        | Apple (VideoToolbox / AudioToolbox)                                      | Metal                                                                | CoreAudio                 | VideoToolbox → IOSurface → sampled directly by Metal                            | Validated on Mac Catalyst and native macOS (x86_64 VM)        |
| **iOS**                          | Apple                                                                    | Metal                                                                | AVAudioEngine / AudioUnit | VideoToolbox → IOSurface → Metal                                                | Validated on the iOS simulator (x86_64); hardware decode on a real device pending |
| **OpenHarmony / HarmonyOS NEXT** | OpenHarmony (AVSource / AVDemuxer + AVCodec, buffer mode)                | Host probe (ArkTS XComponent + GLES, CPU bitmap)                     | OHAudio                  | Not implemented: frames are delivered as CPU software frames                     | Decode + presentation verified on an emulator; no real device |

- **What zero-copy means here:** from decoder to screen, the frame stays a GPU resource with no system-memory round-trip. When a driver rejects an import, the pipeline falls back to a CPU transfer automatically — a slow CPU fallback is an acceptable price; leaving the GPU unused is not.
- **GPUs are aligned to the same vendor automatically:** on hybrid-GPU machines the Vulkan physical device is aligned to the D3D11 default adapter. Cross-vendor imports are not attempted, because tiled layouts carry vendor-private semantics.
- **LibVLC 3.x has no zero-copy:** its callback API delivers CPU pixels only; true zero-copy needs libvlc 4.0.
- **The Apple chain has been validated on Mac Catalyst, native macOS hosts, and the iOS simulator on an x86_64 macOS VM:** AwAUI on native macOS uses Metal → IOSurface and Avalonia uses composition with `MTLSharedEvent` timeline semaphores. On the iOS simulator AwAUI takes the Metal → IOSurface zero-copy path; Avalonia 12 does not expose `ICompositionGpuInterop` there and falls back to Skia CPU presentation. Apple Silicon, hardware decode on a real iOS device, and FFmpeg / LibVLC on macOS are not yet validated.
- **OpenHarmony has emulator results only:** decoding and presentation run on a HarmonyOS emulator (x86_64, API 26), but that emulator registers no hardware codec components at all, so hardware decode and GPU zero-copy cannot be validated there — they wait for a real device; the sandbox seccomp interception also still needs real-device validation. Even when a hardware decoder is selected, this version still delivers buffer-mode CPU software frames.
- **OpenHarmony must be registered explicitly:** the NativeAOT output carries a `linux-musl-*` RID, so OS auto-detection cannot tell OpenHarmony apart — the host calls `AddOpenHarmony()`. The runtime is the official .NET SDK NativeAOT cross-linked against the NDK; no third-party runtime port is involved.
- **WebRTC and GStreamer are explicitly out of scope.**

## Package map

Take what you need; there is no all-in-one package to install:

| Layer            | Packages                                                                                                                  | Why you would reference it                                                            |
| ---------------- | ------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------- |
| Contracts        | `Abstractions`                                                                                                            | Pure interfaces and models, zero implementation, zero external references             |
| Core             | `Core` · `Playback` · `Video` · `Audio` · `Formats` · `Formats.MP4` · `Sources` · `Consumers` · `Composition` · `Interop` | Clock, buffering, frame routing, sessions, sources and demuxing, headless consumption |
| Composition root | `Extensions`                                                                                                              | `AddLingFanMedia()` and the backend-fallback player factory                           |
| Backends         | `Backends.FFmpeg` · `MediaFoundation` · `VLCNative` · `MediaCodec` · `Apple` · `OpenHarmony`                              | Demuxing + decoding                                                                   |
| Renderers        | `Renderers.D3D11` · `Vulkan` · `OpenGL` · `OpenGLES` · `Metal`                                                            | Handing frames to the platform compositor                                             |
| Audio outputs    | `Outputs.Wasapi` · `OpenAL` · `AAudio` · `OpenSles` · `OHAudio` · `CoreAudio` · `AvAudioEngine` · `AppleAudioUnit`           | Pushing PCM to a device                                                               |
| GPU interop      | `GPUShare.D3D11` · `EGL` · `Vulkan` · `Android` · `Apple`                                                                 | Shared surfaces and device alignment — interop only                                   |
| Platforms        | `Platforms` · `Platforms.Windows` · `Platforms.Linux` · `Platforms.MacOS` · `Platforms.IOS` · `Platforms.Android` · `Platforms.OpenHarmony` | Runtime platform detection and per-OS platform services                               |
| Presenters       | `Presenters.Shared` · `Presenters.D3D11` · `Presenters.OpenGL` · `Presenters.Vulkan` · `Presenters.Metal` | Host-side presenter helpers                                                           |

Dependencies point one way: `Abstractions ← Interop / GPUShare ← Backends / Renderers / Outputs / Sources / Formats ← Core / Playback / Consumers`. UI host integrations (Avalonia, AwAUI, MAUI) live in the separate [LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI) repository and depend on these packages — never the reverse.

## Things to know before you ship

- **The async/sync split is hard.** `OpenAsync` / `SeekAsync` / `DisposeAsync` are truly async and take a `CancellationToken`; `PlayAsync` / `PauseAsync` are pure in-memory transitions; `Present`, `Submit` and the decode hot path must stay synchronous. Hiding blocking behind an async signature (`.Wait()` / `.Result`) is not allowed.
- **`StopAsync` does not wait for threads.** It is an O(1) cancellation signal; the join happens in `DisposeAsync`, with a bounded timeout. Prefer `await player.DisposeAsync()` — the synchronous `Dispose()` is a fallback that releases resources without leaking them.
- **Network sources ship with SSRF protection.** `NetworkMediaSource` rejects private / loopback / link-local / reserved addresses at construction and pins the resolved IP for the connection, so a redirect cannot reach an internal address. Seeking re-opens the connection with an HTTP `Range` request, and a server that ignores the range (answering `200` instead of `206`) is detected and refused.
- **Native libraries are yours to deploy.** FFmpeg (`avcodec` / `avformat` / `avutil` / `swscale` …), LibVLC (`libvlc` / `libvlccore`) and, on Linux, `libva` / `libdrm` must ship alongside your published output.
- **Logging is abstractions-only.** The library references `Microsoft.Extensions.Logging.Abstractions` and nothing more; the host supplies the `ILoggerFactory`.

## Documentation

- [Getting Started](https://mofeng-02.github.io/LingFan.Media/guide/getting-started) · [Architecture](https://mofeng-02.github.io/LingFan.Media/guide/architecture) · [Design Philosophy](https://mofeng-02.github.io/LingFan.Media/guide/design-philosophy)
- [Async & Sync Discipline](https://mofeng-02.github.io/LingFan.Media/guide/async-sync) · [Platform Support](https://mofeng-02.github.io/LingFan.Media/guide/platforms) · [Backends](https://mofeng-02.github.io/LingFan.Media/guide/backends)
- [Linux Deployment](https://mofeng-02.github.io/LingFan.Media/guide/linux) · [UI hosts: LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI)
- [API Reference](https://mofeng-02.github.io/LingFan.Media/api/) — generated from the `///` comments in source

## License and compliance

The library's own code is licensed under the **Apache License 2.0** — see [LICENSE](https://github.com/MoFeng-02/LingFan.Media/blob/main/LICENSE).

LingFan.Media contains no codec implementation: its own code is limited to function bindings, pipeline orchestration, frame scheduling and container-structure parsing. FFmpeg and LibVLC are LGPL 2.1+, used only through dynamic linking and replaceable by the user. For the verifiable breakdown, the LGPL obligations and the responsibility matrix by distribution scenario, see [THIRD_PARTY_NOTICES.md](https://github.com/MoFeng-02/LingFan.Media/blob/main/THIRD_PARTY_NOTICES.md) ([中文](https://github.com/MoFeng-02/LingFan.Media/blob/main/THIRD_PARTY_NOTICES.zh.md)). This summary is a factual disclosure, not legal advice.
