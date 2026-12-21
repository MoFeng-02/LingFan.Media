---
title: MAUI Integration
sources: ["src/UI/Maui/LingFan.Media.UI.Maui/LingFan.Media.UI.Maui.csproj", "src/UI/Maui/LingFan.Media.UI.Maui/Extensions/MauiAppBuilderExtensions.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Properties/XmlnsDefinitions.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Controls/VideoView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Controls/VideoView.RendererChain.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Controls/VideoView.Surface.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Handlers/VideoViewHandler.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Interfaces/IMauiRenderSurface.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/MauiVideoPlatformView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/Presenters/Win2DVideoRenderer.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/Presenters/Win2DVideoRenderer.Present.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Windows/Presenters/Win2DVideoRenderer.Gpu.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Platforms/Android/MauiVideoPlatformView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Apple/MauiVideoPlatformView.cs", "src/UI/Maui/LingFan.Media.UI.Maui/Apple/VideoViewHandler.Apple.cs", "src/Renderers/LingFan.Media.Renderers.Metal/Extensions/MetalExtensions.cs", "src/Backends/LingFan.Media.Backends.Apple/AppleExtensions.cs", "src/Backends/LingFan.Media.Backends.Apple/AppleOptions.cs", "src/Outputs/LingFan.Media.Outputs.CoreAudio/CoreAudioExtensions.cs", "src/Outputs/LingFan.Media.Outputs.AvAudioEngine/AvAudioEngineExtensions.cs"]
symbols: ["VideoView", "VideoViewHandler", "IMauiRenderSurface", "MauiXaml", "Win2DVideoRenderer", "Win2DVideoRendererFactory", "OpenGLESRenderer", "OpenGLESRendererFactory", "IVideoRendererFactory", "IVideoRenderer", "IGpuDeviceContext", "IGpuTextureResource", "SoftwareFrameResource", "IMediaPlayer", "MediaBuilder", "AspectRatioMode", "RenderHandleType", "IRenderTarget", "IRendererHealth", "GPUApiType", "MetalRenderer", "MetalRendererFactory", "AppleOptions", "EnableVideoToolboxZeroCopy"]
lang: en
---

# MAUI Integration

`LingFan.Media.UI.Maui` puts a video control into a .NET MAUI app. The control
renders into its own drawing surface, so it never creates a child window and
never punches a hole through the page — any XAML element can sit above or
below the video.

Four platform targets are implemented: **Windows** (Win2D canvas channel),
**Android** (native window channel), and **iOS / Mac Catalyst** (Metal surface
channel). Every other target throws `PlatformNotSupportedException` from
`AddMauiVideoRenderer()` rather than registering a factory that would silently
do nothing.

## Register

Registration is split in two, and both halves are required:

| Call | Receiver | What it does |
| --- | --- | --- |
| `UseLingFanMediaVideo()` | `MauiAppBuilder` | Registers the handler for `VideoView`. |
| `AddMauiVideoRenderer()` | `MediaBuilder` | Registers the platform renderer factory. |

```csharp
using LingFan.Media.Extensions;          // AddLingFanMedia
using LingFan.Media.UI.Maui;                // UseLingFanMediaVideo, AddMauiVideoRenderer
using LingFan.Media.Renderers.D3D11;     // AddD3D11Renderer
using LingFan.Media.Backends.FFmpeg;     // AddFFmpeg
using LingFan.Media.Outputs.Wasapi;      // AddWasapiOutput

public static MauiApp CreateMauiApp()
{
    var builder = MauiApp.CreateBuilder();
    builder.UseMauiApp<App>()
           .UseLingFanMediaVideo();       // 1. handler

    builder.Services.AddLingFanMedia()
            .AddFFmpeg()
            .AddD3D11Renderer()           // 2. shared GPU device (Windows zero-copy)
            .AddMauiVideoRenderer()       // 3. platform renderer
            .AddWasapiOutput();

    return builder.Build();
}
```

Order matters on Windows: `AddD3D11Renderer()` publishes the shared
`IGpuDeviceContext` — the same `ID3D11Device` the decoder produces textures
on. `AddMauiVideoRenderer()` reads it when building the renderer. Without it
the control still plays, but only software frames can be drawn; hardware
frames are skipped with a log entry.

On Android the decoder is MediaCodec and the audio output differs. Ask for
hardware buffer frames explicitly — with the switch off the decoder delivers
system-memory frames and the renderer uploads them:

```csharp
builder.Services.AddLingFanMedia()
        .AddMediaCodec(o => o.EnableHardwareZeroCopy = true)
        .AddMauiVideoRenderer()
        .AddOpenSlesOutput();
```

On iOS and Mac Catalyst the Apple backend supplies the AVAssetReader demuxer
and the VideoToolbox / AudioConverter decoders. `AddMauiVideoRenderer()`
registers the Metal renderer together with the IOSurface zero-copy producer
and device context, so the host does not call `AddMetalRenderer()` separately:

```csharp
builder.Services.AddLingFanMedia()
        .AddApple()
        .AddMauiVideoRenderer()
        .AddCoreAudioOutput();      // Mac Catalyst; on iOS use AddAvAudioEngineOutput()
```

Hardware zero-copy is on by default (`EnableVideoToolboxZeroCopy` in
`AppleOptions`): decoded frames arrive as IOSurface-backed GPU textures and
are sampled directly by the Metal renderer, with software frames as the
fallback. Audio uses `AddAvAudioEngineOutput()` (RemoteIO AudioUnit) on iOS
and `AddCoreAudioOutput()` (DefaultOutput AudioUnit) on Mac Catalyst.

## Inject the service provider

`VideoView` resolves renderers from DI, and it does not get a service provider
from MAUI automatically. Assign it when the page is constructed:

```csharp
public MainPage(IServiceProvider services)
{
    MauiXaml.Init();            // before InitializeComponent — see below
    InitializeComponent();
    Video.Services = services;
}
```

If `Services` is never assigned, the control logs a warning and no video
reaches the screen. It does not fall back to an implicit renderer — an
unknown "who is rendering" is worse than no picture.

`MauiXaml.Init()` is the code reference the XAML compiler requires when a
type is resolved through a custom namespace schema: without it the compiler
cannot find the assembly that defines the type. It also keeps the control
type statically reachable for the trimmer.

## Use the control

```xml
<ContentPage xmlns="http://schemas.microsoft.com/dotnet/2021/maui"
             xmlns:x="http://schemas.microsoft.com/winfx/2009/xaml"
             xmlns:media="https://github.com/MoFeng-02/LingFan.Media">
    <media:VideoView x:Name="Video" AspectRatioMode="Uniform" />
</ContentPage>
```

The package maps its CLR namespace to that URI. The
`clr-namespace:LingFan.Media.UI.Maui;assembly=LingFan.Media.UI.Maui` form keeps
working — the mapping is additive.

| Member | Type | Default | Notes |
| --- | --- | --- | --- |
| `Player` | `IMediaPlayer?` | `null` | Bindable property. |
| `RendererType` | `Type?` | `null` | Matched against the factory type name; the match is tried first. |
| `AspectRatioMode` | `AspectRatioMode` | `Uniform` | Fill / letterbox / crop. |
| `IsLoading` | `bool` | `false` | Read-only; driven by player state. |
| `Services` | `IServiceProvider?` | `null` | Plain CLR property, not bindable. |
| `ActiveRendererFactory` | `Type?` | — | Read-only; which factory won. Diagnostic. |
| `PlayerChanged` | event | — | Raised when `Player` changes. |
| `DisposeMedia()` | method | — | Synchronous release of player and renderer. |

Bind a player only **after** it is open. The property-changed callback is a
synchronous `void` and cannot await:

```csharp
var player = factory.Create();
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
Video.Player = player;
await player.PlayAsync();
```

The control overrides `MeasureOverride` and defaults `HeightRequest` to 240,
because a content-less `View` measures to zero height — which would leave the
platform canvas at zero size and never draw.

## How frames reach the screen

The control subscribes to the same frame channel a headless consumer uses.
There is no second delivery path: `PresentFrame` hands each frame to the
active renderer, and the renderer decides how to put it on screen.

| | Windows | Android | iOS / Mac Catalyst |
| --- | --- | --- | --- |
| Platform surface | Win2D `CanvasControl` | `TextureView` | `UIView` backed by `CAMetalLayer` |
| Reported handle type | `RenderHandleType.None` | `RenderHandleType.Pointer` | `RenderHandleType.Surface` |
| Renderer | `Win2DVideoRenderer` | `OpenGLESRenderer` | `MetalRenderer` |

**Windows.** The renderer attaches a `CanvasDevice` built from the decoder's
own D3D11 device to the control's canvas. A hardware frame (D3D11 NV12) is
converted to BGRA with a `VideoProcessorBlt` on the GPU, wrapped as a canvas
bitmap without a CPU round-trip, and drawn in the canvas draw callback. The
honest boundary: zero CPU copies, two GPU-side operations. A software frame
must be uploaded from CPU memory to the GPU — one unavoidable copy.

The render target is a compositor-managed bitmap surface, not a child window
or swap chain panel, which is what makes overlay content possible.

**Android.** The platform view exposes the `TextureView`'s native window to
the OpenGL ES renderer, which builds an EGL window surface on it. A hardware
buffer frame is imported through `eglCreateImageKHR` and sampled directly in
the shader; a software frame goes through the shader path with a CPU upload.
Frames whose resource is a plain GPU texture are rejected with
`NotSupportedException` — there is no GLES passthrough for them.

Hardware zero-copy on Android requires the decoder to produce hardware buffer
frames, which is opt-in on the MediaCodec backend
(`EnableHardwareZeroCopy`). With it off, frames stay in system memory and the
renderer uploads them.

**iOS / Mac Catalyst.** The platform view is a `UIView` whose backing layer is
a `CAMetalLayer`; it reports that layer's native pointer as
`RenderHandleType.Surface`. The Metal renderer sets the drawable size on
attach, samples GPU-frame textures imported from IOSurface directly in its
shader, and presents each frame through `CAMetalLayer`. `AddApple()` registers
the AVAssetReader demuxer and the VideoToolbox / AudioConverter decoders;
`EnableVideoToolboxZeroCopy` (on by default) lets decoded frames arrive as
IOSurface-backed GPU textures instead of CPU copies, with software frames as
the fallback. Audio output is `AddAvAudioEngineOutput()` (RemoteIO AudioUnit)
on iOS and `AddCoreAudioOutput()` (DefaultOutput AudioUnit) on Mac Catalyst.

## Renderer fallback chain

The control takes every registered `IVideoRendererFactory` in registration
order and tries `Create()` + `Attach(this)` on each. Any exception means "this
renderer cannot work on this host" and the next factory is tried. Registration
order is therefore priority.

What this means in practice on Windows: a renderer that needs a window
pointer cannot attach, because the control reports `RenderHandleType.None` and
returns itself rather than an `IntPtr` as its native handle. A renderer
registered for a swap chain will always lose here — it is not a defect, it is
the fallback chain doing its job. The MAUI-specific Win2D renderer is the one
that accepts this surface.

A renderer may also report itself unhealthy at runtime through
`IRendererHealth`. The control then blacklists that factory and rebuilds the
chain on the UI thread, so a device loss does not leave a dead picture behind.

Set `RendererType` to a factory type name fragment to move one renderer to the
front; leave it `null` to keep registration order.

## Troubleshooting

| Symptom | Where to look |
| --- | --- |
| Audio plays, no picture | `Services` was never assigned; or every factory failed and the control logged an error. Check `ActiveRendererFactory` — `null` means no renderer attached. |
| Only software frames appear, hardware frames skipped | `AddD3D11Renderer()` was not registered, so no shared device reached the renderer. The renderer logs that the host provided no shared device. |
| Frame rate roughly halved | The pending-frame slot holds one frame. When the UI thread draws slower than the pipeline delivers, the new frame is dropped rather than queued. Compare `PresentedFrames` and `DroppedFrames` on the renderer. |
| Picture is black on Android although pixels were written | The platform view must request a redraw after each buffer swap. |
| No zero-copy on Android | The MediaCodec backend was not asked for hardware buffer frames. |
| Renderer logs are hard to find | The Win2D renderer is constructed with the factory's logger, so its entries are categorised under `Win2DVideoRendererFactory`. |

Set `LINGFAN_GLES_DIAG=1` to make the OpenGL ES path read back centre pixels
for the first frames, which separates "drawn black" from "drawn correctly but
never presented".

## Related

- [Architecture](/guide/architecture) — frame routing and session isolation.
- [Platform Support](/guide/platforms) — the per-platform support matrix.
- [Async & Sync Discipline](/guide/async-sync) — why the player property must
  be assigned after opening.
- [Avalonia Integration](/guide/avalonia) — the other UI host package.
