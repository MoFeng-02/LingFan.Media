---
title: Architecture
sources: ["src/Infrastructure/LingFan.Media.Core/MediaPlayer/MediaPlayer.cs", "src/Infrastructure/LingFan.Media.Core/Playback/VideoPipeline.cs", "src/Infrastructure/LingFan.Media.Core/Playback/FrameChannel.cs", "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Core/IFrameChannel.cs", "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IVideoRendererFactory.cs", "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs", "src/Infrastructure/LingFan.Media.Consumers/Sinks/ProcessingFrameSink.cs", "src/Infrastructure/LingFan.Media.Composition/Builder/MediaBuilder.cs"]
symbols: ["IMediaPlayer", "IFrameChannel", "IFrameSink", "IVideoRenderer", "IVideoRendererFactory", "IAudioOutput", "IMediaClock", "IBufferManager", "IMediaSession", "IHeadlessFrameConsumer", "IHeadlessAudioConsumer", "VideoFrame", "AudioFrame", "IGpuPresenter", "IPlatformServices", "MediaBuilder"]
lang: en
---

# Architecture

LingFan.Media is a layered, contract-driven system. The contract layer is the
"law" every other layer depends on; the core orchestrates playback without
knowing any concrete backend or UI; backends, renderers, presenters and outputs
plug in through dependency injection.

## Module map

Every project name carries the `LingFan.Media.` prefix; the table uses the
shortened names and follows the folders under `src/`.

| Area | Projects | Responsibility |
|---|---|---|
| Infrastructure | `Abstractions` | Cross-layer contracts: interfaces, models, enums, events and frame/resource ownership semantics. No implementation; references only the BCL and the DI/logging abstractions. |
| Infrastructure | `Core` | Playback orchestration: session lifetime, clock, buffering, frame routing, pipelines and the pipeline host. References only `Abstractions`. |
| Infrastructure | `Playback` | Backend grouping and fallback: groups demuxers and decoders by backend name and selects one by preference, format/source memory or registration order. |
| Infrastructure | `Sources` | Media origins: local files, wrapped streams and HTTP(S) network streams with range requests and SSRF protection. |
| Infrastructure | `Formats`, `Formats.MP4` | Container probing, metadata and demuxer plumbing (`Formats`); pure-managed MP4/MOV demuxer (`Formats.MP4`). |
| Infrastructure | `Video`, `Audio` | Track models, processing chains, effects, mixing, volume and pipeline configuration for video and audio. |
| Infrastructure | `Composition` | Fluent registration primitives shared by every `AddXxx()` extension: `MediaBuilder`, `MediaOptions`, lazy resolution and platform-registrar hooks. |
| Infrastructure | `Consumers` | Headless consumption: processing frame/audio sinks and no-op renderer/audio-output registrations (`AddHeadlessRenderer()`, `AddSilentAudioOutput()`). |
| Infrastructure | `Interop` | Shared native interop helpers. `ComVTable` is the single vtable-slot dispatch used by COM-based Windows paths and OpenSL ES. |
| Infrastructure | `Extensions` | DI composition root: `AddLingFanMedia()`, named HTTP clients, core service registrations and pipeline options. |
| Backends | `Backends.FFmpeg`, `Backends.MediaFoundation`, `Backends.VLCNative`, `Backends.MediaCodec`, `Backends.Apple`, `Backends.OpenHarmony` | Demuxers and video/audio/subtitle decoders behind the shared contracts, including each platform's hardware-decode path. |
| Renderers | `Renderers.Shared`, `Renderers.D3D11`, `Renderers.Vulkan`, `Renderers.OpenGL`, `Renderers.OpenGLES`, `Renderers.Metal` | GPU video renderers: sample or upload frames onto the GPU, own an API device/context, attach to a render target and present or export GPU surfaces. Every factory call creates a new renderer instance. |
| Presenters | `Presenters.Shared`, `Presenters.D3D11`, `Presenters.Vulkan`, `Presenters.OpenGL`, `Presenters.Metal` | Host-side `IGpuPresenter` implementations that bind a renderer to a native window or layer target supplied by the host. Each presenter creates and owns its own renderer through `IVideoRendererFactory.Create()`. |
| Outputs | `Outputs.Shared`, `Outputs.Wasapi`, `Outputs.OpenAL`, `Outputs.Alsa`, `Outputs.OpenSles`, `Outputs.AAudio`, `Outputs.OHAudio`, `Outputs.AppleAudioUnit`, `Outputs.CoreAudio`, `Outputs.AvAudioEngine` | Audio output factories and device engines: PCM submission, buffering, device position and volume. `AppleAudioUnit` is the shared low-level engine behind `CoreAudio` and `AvAudioEngine`; `Alsa` is a fail-fast stub. Supported backends per platform are listed in [Platform Support](/guide/platforms). |
| GPUShare | `GPUShare.D3D11`, `GPUShare.Vulkan`, `GPUShare.EGL`, `GPUShare.Android`, `GPUShare.Apple` | Low-level GPU interop primitives: shared device/context handles, GPU frame resources, surface export/import, format conversion and device selection. No renderer or pipeline dependency. |
| Apple | `Apple.Shared` | Shared Apple native primitives: CoreFoundation/CoreMedia/CoreVideo/AVFoundation/VideoToolbox/AudioToolbox bindings, Objective-C runtime helpers and safe handles used by the Apple backend, `GPUShare.Apple`, the Metal renderer and Apple audio outputs. |
| Platforms | `Platforms`, `Platforms.Windows`, `Platforms.Linux`, `Platforms.MacOS`, `Platforms.IOS`, `Platforms.Android`, `Platforms.OpenHarmony` | Runtime OS detection (`PlatformDetector`, including OpenHarmony probing) and per-OS `IPlatformServices` implementations plus platform-native interop helpers. Capability flags on `IPlatformServices` describe wired backend and interop paths, not whether a particular session enables them. |

## Dependency direction

Dependencies point one way, toward the contracts:

```mermaid
flowchart TD
    Ext["Extensions"] --> Core
    Ext --> Playback
    Ext --> Sources
    Ext --> Formats
    Ext --> Video
    Ext --> Audio
    Ext --> Composition
    Core --> Abs["Abstractions"]
    Playback --> Abs
    Sources --> Abs
    Formats --> Abs
    Video --> Abs
    Audio --> Abs
    Consumers --> Abs
    Consumers --> Composition
    Composition --> Abs
    Backends --> Abs
    Backends --> Composition
    Backends --> GPUShare
    Backends --> Native["Apple.Shared / Interop / Platforms"]
    Renderers --> Abs
    Renderers --> Composition
    Renderers --> GPUShare
    Renderers --> Native
    Presenters --> Abs
    Presenters --> Composition
    Presenters --> Renderers
    Outputs --> Abs
    Outputs --> Composition
    Outputs --> OutputSupport["Outputs.Shared / AppleAudioUnit / Interop"]
    GPUShare --> Abs
    GPUShare --> Native
    Platforms --> Abs
```

- `Abstractions` references only the BCL,
  `Microsoft.Extensions.DependencyInjection.Abstractions` and
  `Microsoft.Extensions.Logging.Abstractions`.
- `Core`, `Playback`, `Sources`, `Formats`, `Video`, `Audio` and `Composition`
  reference `Abstractions`; `Consumers` and `Formats.MP4` also reference
  `Composition`. None of them references a concrete backend, renderer, output
  or UI framework.
- `Extensions` is the composition root: it references `Core`, `Playback`,
  `Sources`, `Formats`, `Video`, `Audio`, `Composition` and `Abstractions`.
  Concrete backends, renderers and outputs are added by their own `AddXxx()`
  extensions.
- `Interop` and `Apple.Shared` are native support libraries with no project
  references. `GPUShare.*` projects reference `Abstractions` and, where
  applicable, a native support project (`Interop`, `Apple.Shared` or
  `GPUShare.Android`); they do not reference backends, renderers or pipelines.
- Backends reference `Abstractions`, `Composition` and the GPU/native support
  they need (`GPUShare.*`, `Apple.Shared`, `Interop`, `Platforms` for
  OpenHarmony detection). They do not reference renderers, presenters or UI
  frameworks.
- Renderers reference `Abstractions`, `Composition`, `Renderers.Shared` and
  GPU/native support. They do not reference backends, presenters or UI
  frameworks.
- Presenters reference `Abstractions`, `Composition`, `Presenters.Shared` and
  their matching renderer package; handle discovery and window ownership belong
  to the host.
- Audio output packages reference `Abstractions`, `Composition` and the shared
  support they need (`Outputs.Shared`, `AppleAudioUnit`, `Interop`); the `Alsa`
  stub references only `Abstractions` and `Composition`. Apple audio packages do
  not reference the Apple backend.
- Per-OS platform packages reference `Abstractions` only (Linux also references
  DI abstractions for `AddVaApi()`); the `Platforms` detection package has no
  project references. Platform services do not reference backends or renderers;
  their capability flags report paths implemented in those layers.
- UI host integrations (Avalonia, AwAUI, MAUI) live in the separate
  [LingFan.Media.UI](https://github.com/MoFeng-02/LingFan.Media.UI) repository;
  they depend on these packages, never the reverse.
- A type referenced by two or more layers lives in `Abstractions`; a type used by
  a single module stays inside that module.

## Frame routing

Video frames flow through a single channel. There is no second, divergent
delivery path for headless versus UI consumers.

```mermaid
flowchart LR
    VP["VideoPipeline"] --> Sink["videoFrameSink callback"]
    Sink --> CH["FrameChannel.Emit"]
    CH --> S1["IFrameSink subscriber"]
    CH --> S2["IFrameSink subscriber"]
    CH --> EV["VideoFrameAvailable event facade"]
```

- `IFrameChannel` is the port: `Subscribe(IFrameSink)`, `Unsubscribe(IFrameSink)`,
  `Emit(VideoFrame)`. `IFrameSink.OnFrame(VideoFrame)` receives a **read-only
  borrow** — a sink must not dispose the frame or hold a reference after the call
  returns (with multicast subscribers, doing so causes use-after-free).
- Each CPU borrowed frame exposes its pixels through the read-only `ISoftwareFrameResource`
  interface with an isolated pixel copy per subscriber, released by the channel after
  the callback. A subscriber cannot alter the source frame or another subscriber's
  pixels. GPU borrows remain read-only, zero-copy views. High-throughput consumers
  should budget for the additional CPU copies and memory used by multicast delivery.
- The public `IMediaPlayer.VideoFrameAvailable` event is an `Action<VideoFrame>`
  adapter over this same channel. Advanced consumers (recording, thumbnails,
  inference) can implement `IFrameSink` and subscribe directly.
- The headless consumer helpers (`ProcessingFrameSink`, `ProcessingAudioSink`)
  implement `IHeadlessFrameConsumer` / `IHeadlessAudioConsumer` and attach to the
  player; UI hosts subscribe to the same channel and forward frames to a
  presenter, which forwards them to its renderer.
- When a consumer needs a frame beyond the callback, it takes a new frame through
  explicit `TryCopy` (or `TryClone` on shareable resources); a read-only
  `ISoftwareFrameResource` borrow does not support `TryClone` and must use `TryCopy`.
  The pipeline releases the borrowed frame.

## Unified ports (and one intentional asymmetry)

- **Video** is routed through `IFrameChannel` / `IFrameSink`, so any number of
  consumers can observe the same decoded frames.
- **Audio** is submitted directly to `IAudioOutput.Submit`, bypassing the video
  synchronizer. This asymmetry is intentional: audio is the timing master and is
  pushed to the device on its own clock, while video is paced against that clock.

## Headless-first

Every presented frame originates from the same frame channel a headless consumer
uses. A UI host drives an `IGpuPresenter` bound to a native window or layer
target (HWND, CAMetalLayer, window surface); the presenter obtains its own
renderer through `IVideoRendererFactory.Create()`, attaches it to that target,
and calls `IVideoRenderer.Present` for frames from the channel. The core never
creates a native window of its own — rendering is always composed into the
host's surface, so UI controls can freely overlay video. Without a host,
consumers subscribe to the channel directly or use the no-op registrations from
`Consumers`.

## Session isolation and DI lifetimes

- System-level factories (stream factory, decoder/renderer/output factories,
  codec registry) are **singletons** registered once in the composition root.
- Each `IMediaPlayer` owns an independent **session** (`IMediaSession`): its own
  `IMediaClock`, `IBufferManager`, queues, pipelines and renderer instance.
  Session objects are created inside `OpenAsync`, not in the constructor, so a
  player can be constructed cheaply and opened later.
- `IVideoRendererFactory.Create()` returns a **new renderer instance** on every
  call. The factory may hold a shared GPU device/context (D3D11, Vulkan, Metal,
  OpenGL), but each renderer has its own swap chain, render-target attachment and
  session state. D3D11 and Vulkan follow the same per-call instance contract.
- A player creates and owns its renderer during session assembly; releasing the
  session detaches and disposes it. Each UI presenter also calls `Create()` and
  owns its own renderer, detaching and disposing it on release.
- Consequently, every playback session has an independent clock, buffering,
  pipeline and renderer instance. GPU devices/contexts may be shared at the
  factory level, but render targets, swap chains and session state are never
  shared between players.
