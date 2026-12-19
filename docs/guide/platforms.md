---
title: Platform Support
sources: ["README.zh.md", "src/Backends/LingFan.Media.Backends.FFmpeg/LingFan.Media.Backends.FFmpeg.csproj", "src/Backends/LingFan.Media.Backends.MediaCodec/LingFan.Media.Backends.MediaCodec.csproj", "src/Backends/LingFan.Media.Backends.MediaFoundation/LingFan.Media.Backends.MediaFoundation.csproj", "src/Backends/LingFan.Media.Backends.Apple/LingFan.Media.Backends.Apple.csproj", "src/Renderers/LingFan.Media.Renderers.Vulkan/LingFan.Media.Renderers.Vulkan.csproj", "src/Renderers/LingFan.Media.Renderers.Metal/LingFan.Media.Renderers.Metal.csproj", "src/Outputs/LingFan.Media.Outputs.Wasapi/LingFan.Media.Outputs.Wasapi.csproj", "src/Outputs/LingFan.Media.Outputs.OpenAL/LingFan.Media.Outputs.OpenAL.csproj", "src/Outputs/LingFan.Media.Outputs.AAudio/LingFan.Media.Outputs.AAudio.csproj", "src/GPUShare/LingFan.Media.GPUShare.Android/LingFan.Media.GPUShare.Android.csproj", "src/Backends/LingFan.Media.Backends.OpenHarmony/LingFan.Media.Backends.OpenHarmony.csproj", "src/Outputs/LingFan.Media.Outputs.OHAudio/LingFan.Media.Outputs.OHAudio.csproj", "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoColorInfo.cs"]
symbols: ["IVideoRenderer", "IAudioOutput", "IFrameResource", "VideoFrame", "VideoColorInfo", "ColorStandard", "ColorRange", "ColorTransfer", "GPUApiType"]
lang: en
---

# Platform Support

This page is the **single source of truth** for what is supported on each
platform. Other pages link here rather than duplicating the matrix, so support
status is stated once and stays consistent.

Status legend: **Validated** = exercised end-to-end on real hardware;
**Implemented** = code complete, validation pending; **Partial** = some
components present, not yet complete; **Not available** = no implementation.

## Support matrix

| Platform | Overall | Decoding backends | GPU renderers | Audio outputs | GPU zero-copy |
|---|---|---|---|---|---|
| Windows | Validated | Media Foundation, FFmpeg, LibVLC | D3D11, Vulkan, OpenGL | WASAPI | FFmpeg → D3D11 / Vulkan validated; OpenGL implemented; Media Foundation → DXGI shared texture → D3D11 validated (software decode falls back to CPU frames) |
| Linux | Validated | FFmpeg (VAAPI), LibVLC (implemented) | Vulkan, OpenGL | OpenAL | VAAPI → dma-buf → Vulkan validated (Intel iHD); OpenGL falls back to CPU upload where driver import is limited |
| Android | Validated (on device) | MediaCodec (hardware `c2` preferred) | Skia GPU via GLES / EGL bridge | OpenSL ES, AAudio | MediaCodec → Surface / AHardwareBuffer → GLES/EGL → Skia same-device sampling; ByteBuffer CPU fallback retained |
| macOS | Validated (Mac Catalyst and native macOS, VM) | Apple (VideoToolbox / AudioToolbox), FFmpeg, LibVLC | Metal (validated via Mac Catalyst, AwAUI and Avalonia) | CoreAudio (validated), AVAudioEngine / AudioUnit | VideoToolbox → IOSurface → Metal validated on x86_64 VM; AwAUI and Avalonia composition zero-copy paths validated |
| iOS | Validated on the x86_64 simulator; real-device hardware decode pending | Apple (implemented) | Metal (validated on the simulator) | AVAudioEngine / AudioUnit | AwAUI Metal → IOSurface zero-copy validated on the simulator; Avalonia falls back to CPU Skia where ICompositionGpuInterop is unavailable |
| **OpenHarmony / HarmonyOS NEXT** | Implemented (emulator-validated) | OpenHarmony (AVSource / AVDemuxer + AVCodec, buffer mode) | AwAUI probe (ArkTS XComponent + GLES, CPU bitmap) | OHAudio | Not implemented: CPU software frames |

WebRTC and GStreamer are explicitly out of scope (see [Backends](/guide/backends)).

## Windows

The reference platform. Media Foundation, FFmpeg and LibVLC all open local and
network sources. FFmpeg hardware decode (D3D11VA / DXVA2) imports into D3D11 and
Vulkan without a CPU round-trip; on mixed-GPU machines the Vulkan physical device
is aligned to the D3D11 default adapter automatically. Media Foundation hardware
decode (DXVA) delivers DXGI shared textures that the D3D11 renderer imports on
the decoder's own D3D11 device — a validated zero-copy path with no CPU
round-trip; software decode or formats without a DXGI output fall back to CPU
frames.

## Linux

FFmpeg with VAAPI hardware decode renders through Vulkan with a validated
zero-copy path (dma-buf import, Intel iHD). A `vaSyncSurface` fence is issued
before a surface is exported, because the decoder does not implicitly synchronize
the hardware surface. OpenGL uses the same dma-buf import path but falls back to
CPU upload where Mesa's single-plane tiling import support is limited; the picture
remains correct. OpenAL provides audio output. See [Linux Deployment](/guide/linux)
for the runtime prerequisites and hardware-decode setup.

## Android

The on-device presentation chain is:

```mermaid
flowchart LR
    MC["MediaCodec (Surface output)"] --> BR["GLES / EGL bridge"]
    BR --> AHB["RGBA AHardwareBuffer"]
    AHB --> SK["Skia GPU renderer (same-device sampling)"]
    MC -. fallback .-> BB["ByteBuffer CPU path"]
```

- Hardware decoders (`c2.*`) are preferred; on failure the codec is released and
  rebuilt, with a software decoder as the final fallback.
- A ByteBuffer CPU path is retained as a cross-vendor fallback for devices whose
  hardware output cannot be imported.
- **Color information travels with the frame.** `VideoFrame.ColorInfo`
  (`VideoColorInfo` with `ColorStandard`, `ColorRange`, `ColorTransfer`) is filled
  from the decoder's output format, and the renderer selects the matching
  conversion matrix and range offset rather than hard-coding one matrix. When the
  decoder does not report color keys, a documented default is used. This avoids
  the wrong-matrix color casts that appear when content metadata is ignored.

## Apple (macOS / iOS)

On macOS, the Apple backend (AVFoundation demuxing, VideoToolbox hardware decode,
AudioToolbox decode), the Metal renderer and CoreAudio output are validated
end-to-end through the Mac Catalyst MAUI probe on an x86_64 macOS 26.x virtual
machine with Xcode 26.6 and .NET SDK 10.0.303 (with its matching Apple workloads:
Apple SDK 26.5.10315, MAUI 10.0.20). Native macOS hosts have also been validated on
the same VM: AwAUI uses Metal → BGRA IOSurface zero-copy presentation, and
Avalonia uses composition with `MTLSharedEvent` timeline semaphores over
`IOSurfaceRef`.

iOS has been run-validated on the x86_64 simulator with the same Apple backend:
AwAUI takes the Metal → IOSurface zero-copy path; Avalonia 12 does not expose
`ICompositionGpuInterop` there and falls back to CPU Skia presentation. The
simulator does not provide a hardware VideoToolbox decoder, so real-device
hardware decode is still pending. Apple Silicon, and the FFmpeg / LibVLC backends
on macOS, are not yet validated.

## OpenHarmony / HarmonyOS NEXT

The OpenHarmony backend (AVSource / AVDemuxer + AVCodec, buffer mode) delivers
CPU software frames. Register it explicitly with `AddOpenHarmony()`: NativeAOT
output carries a `linux-musl-*` RID, so OS auto-detection cannot identify
OpenHarmony. OHAudio output is available through `AddOHAudioOutput()`.

Decoding and presentation are validated on an x86_64 API 26 HarmonyOS emulator:
the AwAUI probe hosts a `GpuViewport` in an ArkTS `XComponent` + OpenGL ES surface
and presents bitmaps produced by `AwAuiVideoPresenter`. The emulator registers no
hardware codec components, so hardware decode, GPU zero-copy, and real-device
behavior (including the sandbox seccomp interception) remain unverified.

## Choosing components for a target

Register the renderer and audio output that match the platform:

| Target | Renderer | Audio output |
|---|---|---|
| Windows | `AddD3D11Renderer()` (or Vulkan / OpenGL) | `AddWasapiOutput()` |
| Linux | `AddVulkanRenderer()` or `AddOpenGLRenderer()` | `AddOpenALOutput()` |
| Android | Skia GPU presenter (UI layer) | OpenSL ES / AAudio output |
| macOS | Metal renderer (`AddMauiVideoRenderer()` for MAUI, `AddMetalRenderer()` + `AddAwAuiVideoRenderer()` for AwAUI, `AddCompositionRenderer()` for Avalonia) | CoreAudio (`AddCoreAudioOutput()`) |
| iOS | Metal renderer (`AddMauiVideoRenderer()` for MAUI, `AddMetalRenderer()` + `AddAwAuiVideoRenderer()` for AwAUI) | AVAudioEngine / AudioUnit (`AddAvAudioEngineOutput()`) |
| OpenHarmony / HarmonyOS NEXT | AwAUI probe (`GpuViewport` + `AwAuiVideoPresenter`, CPU bitmap) | OHAudio (`AddOHAudioOutput()`) |

The decoding backend (`AddFFmpeg()`, `AddMediaFoundation()`, `AddVLCNative()`,
MediaCodec) is chosen independently of the renderer; see [Backends](/guide/backends).
