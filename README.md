<p align="center">
  <img src="logo/LingFan.png" alt="LingFan Media" width="220" />
</p>

# LingFan.Media (灵泛)

> 中文文档：[README.zh.md](README.zh.md)

**LingFan.Media (灵泛)** is a cross-platform media infrastructure for the .NET platform. It provides a modular, DI-friendly, and AOT-ready abstraction layer that decouples core playback logic from the concrete engines (decoders, demuxers, renderers, audio outputs) so they can be swapped by platform, licensing, or deployment.

> **Note:** This is not a conventional media infrastructure layer. It differs from one in ways a short description cannot capture — refer to the source code for the specifics.

> Status: The library is actively developed on **.NET 10**. **Windows, Linux, and Android** are supported, tested targets — Windows through the MediaFoundation / FFmpeg / LibVLC backends; Linux through the FFmpeg backend (VAAPI hardware decode + Vulkan / OpenGL renderers, OpenAL audio, tested), with the LibVLC backend implemented there but not yet validated; Android is validated on real devices (MediaCodec hardware decode + AHB zero-copy presentation); **macOS is validated on an x86_64 virtual machine for the Mac Catalyst chain** (Apple backend with VideoToolbox hardware decode + Metal renderer zero-copy presentation + CoreAudio audio output, local-file end-to-end playback through the MAUI probe); **iOS is on hold — no real device is available, so it has not been run-validated yet** (see [Platform & backend status](#platform--backend-status)). It is not yet a feature-complete, every-platform media framework — the design is built to get there without breaking the public surface. **Local-file and network sources are both validated end-to-end on Windows**: network playback, range-based seeking and mid-playback seeking were exercised against an HTTP source with `Accept-Ranges` support, playing to natural end with zero dropped frames.

## Why another media layer

- **Modular, not monolithic.** Backends, renderers, and audio outputs are independent components registered through dependency injection. Adding or replacing one does not touch the core.
- **DI-driven composition.** You assemble exactly the pipeline you need (`AddLingFanMedia().AddFFmpeg().AddD3D11Renderer().AddWasapiOutput()`) instead of pulling in a fixed engine.
- **AOT-ready.** The codebase targets `net10.0` with `IsAotCompatible=true`, avoids reflection-based activation and `ComImport`, and uses source-generated P/Invoke (`[LibraryImport]`) for native interop, so it can be published as a NativeAOT binary.
- **Headless-first.** The same playback pipeline drives both server-side / off-screen processing and on-screen rendering. Video frames are delivered through a single frame channel; headless consumers subscribe to frames, while UI renderers present them to the platform compositor.
- **Contract layer stays clean.** Higher layers depend only on the `Abstractions` contracts; concrete backends and renderers are injected, preserving dependency inversion.

## Platform & backend status

| Platform | Status | Available backends |
| --- | --- | --- |
| **Windows** | Supported (tested) | MediaFoundation (native, hardware-decode capable), FFmpeg, LibVLC |
| **Linux** | Supported (tested: FFmpeg — VAAPI hardware decode + Vulkan / OpenGL renderers + OpenAL audio; LibVLC backend pending validation) | FFmpeg, LibVLC |
| **Android** | Supported (real-device tested: MediaCodec hardware decode + AHB zero-copy presentation; OpenSL ES / AAudio audio implemented) | MediaCodec, FFmpeg, LibVLC |
| **macOS** | Supported for Mac Catalyst (validated on an x86_64 macOS virtual machine: Apple backend (VideoToolbox hardware decode + AudioToolbox decode) + Metal renderer zero-copy presentation + CoreAudio audio output; local-file end-to-end playback through the MAUI probe. Native macOS hosts, FFmpeg / LibVLC backends and Apple Silicon are not yet validated) | Apple, FFmpeg, LibVLC |
| **iOS** | Implemented, pending real-device validation (Apple backend, Metal renderer, AVAudioEngine audio; not yet run on a device or simulator) | Apple, FFmpeg, LibVLC |

Backends share one pluggable model, so the same `IMediaPlayer` surface works regardless of which engine is selected. The backend selection is resolved at runtime based on what you registered.

> Note: WebRTC / GStreamer are explicitly out of the current scope.

## Status & maturity

The library is further along in some areas than others. The table below marks each capability as validated end-to-end, implemented but not yet runtime-validated, under active validation, on the roadmap, or explicitly out of scope.

**Maturity journey:** V1 Windows (validated) → multi-backend (validated) → Linux (validated: FFmpeg + VAAPI hardware decode + Vulkan zero-copy + OpenAL) → Android (real-device validated) → macOS (Mac Catalyst chain validated on an x86_64 virtual machine: Apple backend + Metal renderer + CoreAudio) → iOS (implemented, pending real-device validation). WebRTC and GStreamer are out of scope.

| Capability | Status |
| --- | --- |
| Local-file playback (Windows) | **Validated** |
| Local-file playback (Linux) | **Validated** |
| D3D11 renderer (Windows) | **Validated** |
| WASAPI audio output (Windows) | **Validated** |
| Headless frame delivery (frame channel) | **Validated** |
| MediaFoundation backend | **Validated** |
| FFmpeg backend | **Validated** |
| LibVLC backend (Windows) | **Validated** |
| LibVLC backend (Linux) | Implemented, not yet validated |
| GPU zero-copy — FFmpeg backend (Windows: D3D11, Vulkan) | **Validated** |
| GPU zero-copy — FFmpeg backend (Windows: OpenGL) | Implemented (same import path) |
| GPU zero-copy — MediaFoundation backend (Windows: DXVA → DXGI texture → D3D11 renderer) | **Validated** |
| VAAPI hardware decode (Linux, FFmpeg backend) | **Validated** |
| GPU zero-copy — FFmpeg backend (Linux: Vulkan, VAAPI → dma_buf) | **Validated** |
| GPU zero-copy — FFmpeg backend (Linux: OpenGL) | **Validated** |
| Linux (FFmpeg + Vulkan / OpenGL + OpenAL; LibVLC pending validation) | **Validated** (local file, end-to-end) |
| Local playback (Android, real device: MediaCodec hardware decode + presentation chain) | **Validated** |
| MediaCodec hardware decode (Android, real device) | **Validated** |
| GPU zero-copy — MediaCodec (Android: AHB → Skia GPU sampling) | **Validated** (real device) |
| OpenSL ES / AAudio audio output (Android) | Implemented |
| Vulkan renderer (FFmpeg zero-copy path, Windows) | **Validated** |
| OpenGL renderer (FFmpeg zero-copy path, Windows) | Implemented |
| Network sources (`NetworkMediaSource` + SSRF) | **Validated on Windows** (HTTP source with `Accept-Ranges`, end-to-end) |
| Streaming playback + mid-playback seeking over HTTP range | **Validated on Windows** (played to natural end, zero dropped frames) |
| macOS (Mac Catalyst: Apple backend + Metal renderer + CoreAudio output, MAUI probe) | **Validated** (x86_64 macOS virtual machine, local file end-to-end) |
| GPU zero-copy — Apple backend (VideoToolbox hardware decode → IOSurface → direct Metal sampling) | **Validated** (x86_64 macOS virtual machine, Mac Catalyst probe) |
| CoreAudio audio output (macOS / Mac Catalyst) | **Validated** (Mac Catalyst probe; native macOS hosts not separately validated) |
| iOS (Apple backend + Metal renderer + AVAudioEngine output) | Implemented, pending real-device validation (no device available) |
| WebRTC / GStreamer | Out of scope |

> The validated Windows path exercises the core abstraction, rendering, audio output, and headless frame delivery on a local file. Network sources are validated on Windows too (including DNS-pinning SSRF protection): playback, range-based seeking and mid-playback seeking were exercised against an HTTP source that supports `Accept-Ranges`, each run playing to its natural end with zero dropped frames.

> **Hardware decode:** On Windows, Media Foundation hardware-decodes through DXVA when a supported hardware decoder is available. Once the D3D11 device manager is bound to the decoder before type negotiation, decoded frames delivered as DXGI textures are imported directly by the renderers, with no CPU round-trip; frames the decoder delivers in system memory use the CPU upload path. FFmpeg hardware-decodes through D3D11VA on supported GPUs (software decode is the fallback). LibVLC 3.x delivers CPU pixels through its callback API.
>
> **Correction (2026-12-01).** Earlier revisions of this README claimed that Media Foundation "returns frames through CPU memory (hybrid decode)" and that this was "an MFT limitation, not a defect in LingFan.Media". **That claim was wrong.** The CPU round-trip came from this library's own hand-written COM GUID/IID constants and an undersized `PROPVARIANT`, not from the platform: the DXGI texture query was issued with a wrong interface ID and could only ever fail, so a working zero-copy path was misread as an inherent MFT limitation. It was a parameter-level bug on our side. With the constants corrected against the Windows SDK headers, the MF backend reports GPU zero-copy for every decoded frame on the validated DXGI-texture path. This note is kept here for a while on purpose: a platform limitation should be verified against authoritative SDK values before it is published.
>
> **GPU zero-copy:** The FFmpeg backend presents decoded frames as GPU textures that the D3D11 / Vulkan / OpenGL renderers import directly, with no CPU round-trip. This is validated on Windows, including hybrid-GPU systems where the Vulkan physical device is automatically aligned to the D3D11 default adapter so the shared texture is imported on the same GPU. The Media Foundation backend now does the same through DXGI textures imported on the decoder's own D3D11 device. LibVLC 3.x delivers CPU pixels through its callback API, so it also uses a CPU copy; true zero-copy for LibVLC requires libvlc 4.0 and is not yet adopted.
>
> **Linux hardware decode & zero-copy:** The FFmpeg backend hardware-decodes through VAAPI (validated on Intel iHD), and the exported dma_buf is imported directly by both the Vulkan and OpenGL renderers for presentation (both validated), with 8-bit (NV12) and 10-bit (P010) content both taking the GPU zero-copy path. Renderer-to-decoder GPU vendor alignment is automatic — cross-vendor imports are not supported, since tiled layouts carry vendor-private semantics. When the driver rejects an import the pipeline falls back to a CPU transfer automatically, always keeping the picture correct. A `vaSyncSurface` fence is issued before export so external consumers always observe fully decoded frames.
>
> **Android hardware decode & zero-copy:** The MediaCodec backend outputs through Surface/AHardwareBuffer (with a c2 hardware-decoder preference), decoded content is bridged through GLES/EGL into an AHB, and the Skia GPU renderer samples it directly on the same device — validated on real hardware. Cross-vendor devices keep a ByteBuffer CPU path as the fallback. Audio plays through OpenSL ES / AAudio (implemented).

### macOS validation environment & scope

The macOS chain was validated end-to-end on an **x86_64 macOS 26.x virtual machine** with this toolchain:

| Component | Version / notes |
| --- | --- |
| macOS | 26.x (x86_64 virtual machine) |
| Xcode | 26.6 (iOS 26.5 SDK, Metal toolchain) |
| .NET SDK | 10.0.303 |
| Workloads | `maui-maccatalyst`, `maui-ios` paired with .NET SDK 10.0.303 (Apple SDK 26.5.10315, MAUI 10.0.20) |

Note: the Apple workloads (27.2) bound by .NET 10.0.405 by default require Xcode 27.2, and Xcode 27.x is arm64-only; on the Intel virtual machine the build uses Xcode 26.6 with .NET SDK 10.0.303 and its matching Apple workloads.

**Validated:** the Mac Catalyst (`net10.0-maccatalyst`, `maccatalyst-x64`) target of `LingFan.Media.MauiProbe` builds natively on macOS and presents through `MetalRendererFactory`; H.264 is decoded by VideoToolbox (hardware decoding preferred, automatic software fallback as described below) and the decoded frames are sampled directly by Metal as IOSurface-backed GPU textures (all frames take the GPU zero-copy path, no CPU software copy); audio plays through CoreAudio (AudioUnit DefaultOutput) and drives the master clock; a local MP4 plays to its natural end.

**Not yet validated:** iOS device / simulator runs and `.ipa` packaging or signing; native macOS (AppKit) hosts with MAUI; Apple Silicon (arm64); the FFmpeg / LibVLC backends on macOS; network sources.

**Known issue (hardware decode on a virtualized GPU):** on the virtualized GPU of the x86_64 test VM, the VideoToolbox hardware decoder intermittently returns frames whose luma plane is entirely zero (with only chroma residue left) while the decoded IOSurface is being sampled by Metal as a texture. The same pipeline is unaffected when frames are delivered through CPU copies, or when VideoToolbox decodes in software. The Apple video decoder therefore samples the luma plane of hardware-decoded GPU zero-copy frames before delivery: an all-zero luma frame is dropped instead of displayed, and the session switches to software decoding by recreating the VideoToolbox session without hardware acceleration and replaying the current GOP from its keyframe to restore reference frames. In a session that has switched, `IVideoDecoder.IsHardwareAccelerated` reports `false`; sessions without empty frames keep hardware decoding. This behavior is validated on the virtual machine; real Apple GPUs have not yet been validated. Playback completion and audio output are unaffected.

## Validated hardware

| Platform | Device | CPU | Memory | Graphics |
| --- | --- | --- | --- | --- |
| Windows | Acer Nitro AN515-45 | AMD Ryzen 7 5800H (8 cores / 16 threads) | 16 GB | Integrated AMD Radeon Graphics; discrete NVIDIA GeForce RTX 3060 Laptop GPU |
| Linux | Balrog-T50(TI) | Intel Core i5-8300H (8 threads) | 8 GB | Integrated Intel UHD Graphics 630; discrete NVIDIA GeForce GTX 1050 Mobile |
| macOS | macOS virtual machine (x86_64) | x86_64 virtual CPU | 8 GB | Virtualized GPU (Metal-capable); virtual audio output |

## Installation

LingFan.Media is built from this repository. Production libraries are packed via `dotnet pack` (Apache-2.0, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party LGPL obligations such as FFmpeg and LibVLC).

Reference the projects you need, or consume the produced NuGet packages in your application.

## Quick start

```csharp
using Microsoft.Extensions.DependencyInjection;
using LingFan.Media.Abstractions;        // IMediaPlayer, IMediaPlayerFactory, IMediaSource
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Outputs.WASAPI;      // AddWasapiOutput
using LingFan.Media.Sources;             // FileMediaSource

// 1. Compose the pipeline (backends + renderer + audio output).
var services = new ServiceCollection();
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();
var provider = services.BuildServiceProvider();

// 2. Resolve a player. The fallback factory auto-selects a registered backend.
var factory = provider.GetRequiredService<IMediaPlayerFactory>();
using var player = factory.Create();

// 3. Headless: subscribe to frames. (For on-screen rendering, attach a UI presenter instead.)
player.VideoFrameAvailable += (VideoFrame frame) =>
{
    // Read-only borrow the frame inside the callback.
    // Do NOT Dispose it and do not retain the reference across threads.
};

// 4. Open and play.
await player.OpenAsync(new FileMediaSource(@"C:\videos\clip.mp4"));
await player.PlayAsync();

// Control during playback:
await player.PauseAsync();
await player.SeekAsync(TimeSpan.FromSeconds(30));

// When finished:
await player.StopAsync();
await player.DisposeAsync();
```

### Choosing a backend explicitly

`AddMediaFoundation()` (Windows), `AddFFmpeg()`, and `AddVLCNative()` register their factories into the DI container. When multiple are registered, the runtime selects one in registration order and falls back if a backend cannot handle the source. To force a specific backend, use the `IMediaPlayerFactory.Create(...)` overload that accepts an explicit backend group.

### Network sources

`NetworkMediaSource` is implemented with DNS-pinning–based SSRF protection: private, loopback, link-local, and reserved/CGNAT addresses are rejected at construction, and the resolved IP is pinned for the actual connection so a redirected URL cannot reach an internal address. Seeking in a network stream is carried out by reopening the connection with an HTTP `Range` request rather than by seeking the underlying socket, and a server that ignores the range (answering `200` instead of `206`) is detected and refused so playback is never silently repositioned to the wrong place. Opening headers (user agent, user-supplied headers, cookies) are collected on the stream contract so address-based backends can forward them. **Network playback is validated end-to-end**: playback, range seeking and mid-playback seeking were exercised against an HTTP source supporting `Accept-Ranges`, each run reaching its natural end with zero dropped frames.

## Architecture in brief

```
┌─────────────────────────────────────────────┐
│  Abstractions (contracts: IMediaPlayer,      │
│  IMediaSource, IFrameChannel, frame models) │  ← zero external references
├─────────────────────────────────────────────┤
│  Core / Playback  (orchestration, clock,     │
│  frame routing, session lifecycle)          │
├──────────────┬───────────────┬───────────────┤
│  Backends    │  Renderers    │  Audio Outputs │  ← pluggable, DI-registered
│ (MF/FFmpeg/  │ (D3D11/      │  (WASAPI /     │
│  VLC)        │  Vulkan/GL)  │   headless)    │
└──────────────┴───────────────┴───────────────┘
```

- **Frame routing** is unified: every decoded video frame flows through one frame channel. A headless consumer borrows frames via the `VideoFrameAvailable` event; a UI renderer presents them to the platform compositor. There is no second, divergent delivery path.
- **Session isolation**: each `IMediaPlayer` owns an independent session (clock, buffers, pipelines). Infrastructure factories are singletons; sessions are created per player.
- **Processing modes**: `Mode = ProcessingMode.Fastest` disables A/V synchronization and real-time throttling for batch / offline scenarios (ML inference, frame analysis); `RealTime` is the default for normal playback. Note: no encoder is built in — `Fastest` speeds up frame delivery, it does not transcode.

## Usage notes & caveats

- **Async / sync split.** I/O-bound operations expose async signatures (`OpenAsync`, `StopAsync`, `SeekAsync`) and accept a `CancellationToken`. Pure in-memory state transitions (`PlayAsync`, `PauseAsync`) are fast synchronous awaits and take no token. Prefer `await` over blocking calls.
- **Frame borrowing.** In `VideoFrameAvailable` / `AudioDataAvailable` callbacks you may only *read* the supplied frame and must copy any data you need synchronously; never `Dispose` or hold the reference after the callback returns.
- **AOT publishing.** Because the library is `IsAotCompatible`, host applications can publish as NativeAOT. Native decoder libraries (e.g. FFmpeg/LibVLC) are not bundled in this project's packages; the host application deploys them alongside the published output.
- **Logging.** LingFan.Media depends only on `Microsoft.Extensions.Logging.Abstractions`; the host application supplies the concrete `ILoggerFactory`.

## License & compliance

Licensed under the **Apache License, Version 2.0** — see [LICENSE](LICENSE).

LingFan.Media contains no codec implementation: its own code is limited to function bindings, pipeline orchestration, frame scheduling and container-structure parsing. This repository and its NuGet packages ship no third-party codec sources or binaries; native shared libraries (FFmpeg, LibVLC) are deployed by the host application and dynamically linked at runtime. No license to third-party codec patents (H.264/AVC, H.265/HEVC, AAC, …) is granted by this project; assessing and obtaining any required licenses is the responsibility of the integrator/distributor.

For the verifiable breakdown, LGPL obligations and the responsibility matrix by distribution scenario, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) ([中文](THIRD_PARTY_NOTICES.zh.md)). This summary is a factual disclosure, not legal advice.
