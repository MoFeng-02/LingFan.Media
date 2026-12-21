# LingFan.Media.UI.Maui

.NET MAUI integration: a `VideoView` handler and a platform video renderer, with zero-copy output on Windows, Android, iOS and Mac Catalyst.

## What it is

Two calls, both needed:

| Call | Where | What it does |
| --- | --- | --- |
| `UseLingFanMediaVideo()` | `MauiProgram.CreateMauiApp` | Registers the `VideoViewHandler` so the MAUI control has a platform implementation. |
| `AddMauiVideoRenderer()` | your DI setup | Registers the platform video renderer: Win2D on Windows, OpenGL ES on Android, Metal on iOS and Mac Catalyst. |

Windows, Android, iOS and Mac Catalyst are implemented. On any other target `AddMauiVideoRenderer()` throws `PlatformNotSupportedException` rather than registering a factory that would do nothing.

## How to use it

```csharp
// MauiProgram.cs
public static MauiApp CreateMauiApp()
{
    var builder = MauiApp.CreateBuilder();
    builder
        .UseMauiApp<App>()
        .UseLingFanMediaVideo();

    builder.Services.AddLingFanMedia()
            .AddFFmpeg()
            .AddD3D11Renderer()        // shared GPU device — required for Windows zero-copy
            .AddMauiVideoRenderer()    // must come after AddD3D11Renderer
            .AddWasapiOutput();

    return builder.Build();
}
```

`AddD3D11Renderer()` publishes the shared GPU device context — the same device the decoder produces textures on. Without it the control still plays, but only software frames can be drawn and hardware frames are skipped with a log entry.

On Android the decoder is MediaCodec. Ask for hardware buffer frames explicitly; with the switch off the decoder delivers system-memory frames and the renderer uploads them:

```csharp
builder.Services.AddLingFanMedia()
        .AddMediaCodec(o => o.EnableHardwareZeroCopy = true)
        .AddMauiVideoRenderer()
        .AddOpenSlesOutput();
```

On iOS and Mac Catalyst the Apple backend supplies the AVAssetReader demuxer and the VideoToolbox / AudioConverter decoders. `AddMauiVideoRenderer()` registers the Metal renderer together with the IOSurface zero-copy producer and device context, so the host does not call `AddMetalRenderer()` separately:

```csharp
builder.Services.AddLingFanMedia()
        .AddApple()
        .AddMauiVideoRenderer()
        .AddCoreAudioOutput();      // Mac Catalyst; on iOS use AddAvAudioEngineOutput()
```

Hardware zero-copy is on by default (`EnableVideoToolboxZeroCopy` in `AppleOptions`): decoded frames arrive as IOSurface-backed GPU textures and are sampled directly by the Metal renderer, with software frames as the fallback. Audio uses `AddAvAudioEngineOutput()` (RemoteIO AudioUnit) on iOS and `AddCoreAudioOutput()` (DefaultOutput AudioUnit) on Mac Catalyst.

The control resolves its renderers from DI, and MAUI does not hand it a service provider automatically. Assign it when the page is constructed, otherwise no video reaches the screen:

```csharp
public MainPage(IServiceProvider services)
{
    MauiXaml.Init();            // required before InitializeComponent
    InitializeComponent();
    Video.Services = services;
}
```

`MauiXaml.Init()` is the code reference the XAML compiler requires when a type is resolved through a custom namespace schema; without it the compiler cannot find the assembly that defines the type. It also keeps the control type statically reachable for the trimmer.

Then in XAML:

```xml
<ContentPage xmlns:media="https://github.com/MoFeng-02/LingFan.Media">
    <media:VideoView x:Name="Video" AspectRatioMode="Uniform" />
</ContentPage>
```

The package maps its CLR namespace to that URI. The `clr-namespace:LingFan.Media.UI.Maui;assembly=LingFan.Media.UI.Maui` form keeps working — the mapping is additive.

Bind a player only **after** it is open — the property-changed callback is a synchronous `void` and cannot await:

```csharp
var player = factory.Create();
await player.OpenAsync(new FileMediaSource("path/to/video.mp4"));
Video.Player = player;
await player.PlayAsync();
```

### Control members

| Member | Type | Default |
| --- | --- | --- |
| `Player` | `IMediaPlayer?` | `null` |
| `RendererType` | `Type?` | `null` — matched against the factory type name, tried first |
| `AspectRatioMode` | `AspectRatioMode` | `Uniform` |
| `IsLoading` | `bool` | `false` — read-only |
| `Services` | `IServiceProvider?` | `null` |
| `ActiveRendererFactory` | `Type?` | read-only; which factory won |
| `PlayerChanged` | event | — |
| `DisposeMedia()` | method | synchronous release |

## Design notes

- **Three platform channels.** Windows goes through a Win2D canvas control; Android exposes the `TextureView`'s native window to the OpenGL ES renderer; Apple platforms expose the control's `CAMetalLayer` to the Metal renderer as a `Surface` handle (`RenderHandleType.Surface`). All render into the control's own surface, so there is no child window and no airspace hole — any XAML element can sit above or below the video.
- **Windows zero-copy, honestly bounded.** A hardware frame is converted to BGRA on the GPU and wrapped as a canvas bitmap without a CPU round-trip: zero CPU copies, two GPU-side operations. A software frame must be uploaded once from CPU memory.
- **Apple zero-copy.** A VideoToolbox frame backed by an IOSurface is imported into a Metal texture and sampled directly by the Metal renderer; a software frame is uploaded from CPU memory. iOS and Mac Catalyst share the same UIKit platform view (a `UIView` whose backing layer is `CAMetalLayer`).
- **One pending frame, not a queue.** The renderer holds a single slot. When the UI thread draws slower than the pipeline delivers, the new frame is dropped and counted rather than queued, because queuing would let latency grow without bound.
- **The fallback chain is exception-driven.** The control tries every registered renderer factory in registration order; a renderer that cannot attach on this host throws and the next one is tried. A renderer needing a window pointer always loses inside the control, which reports no pointer handle by design.
- **Android zero-copy is opt-in.** Hardware buffer frames require `EnableHardwareZeroCopy` on the MediaCodec backend; frames whose resource is a plain GPU texture are rejected by the OpenGL ES renderer.
- **Multi-targeted by host.** The project enables only the target frameworks the current machine has MAUI workloads for, so it builds on Windows and on macOS without requiring every workload. `EnableAndroidTargets` / `EnableAppleTargets` turn on cross-targeting explicitly. The Apple targets need the `maui-ios` / `maui-maccatalyst` workloads; they compile on Windows (the probe produces assemblies), while creating a signed app bundle or ipa requires a Mac build host.
- **AOT compatible.** No reflection; the Win2D path goes through the shared vtable helper.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the MAUI zero-copy notes.
