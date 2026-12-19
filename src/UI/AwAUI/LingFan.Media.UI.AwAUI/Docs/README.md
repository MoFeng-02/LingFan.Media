# LingFan.Media.UI.AwAUI

AwAUI integration for LingFan.Media: presents decoded video frames inside an AwAUI `GpuViewport`, either as GPU textures imported through `GpuSurface` or as CPU bitmaps with `PresentSoftwareFallback`.

## What it provides

- `VideoView` — a reusable AwAUI component that resolves an `IAwAuiVideoRenderer` from DI, owns the `GpuViewport` callbacks and subscribes to `IMediaPlayer.VideoFrameAvailable` for its `Player`. It can be placed in any page like a normal AwAUI node.
- `IAwAuiVideoRenderer` / `IAwAuiVideoStats` — the renderer bridge contract used by the view and optional runtime counters for status text and diagnostics.
- `AddAwAuiVideoRenderer()` — a `MediaBuilder` extension that registers the AwAUI video renderer factory (`IVideoRendererFactory`). On Windows it selects the D3D11 hardware-frame zero-copy renderer with CPU bitmap fallback; on macOS/iOS it selects the Metal → IOSurface zero-copy renderer with CPU bitmap fallback; on other platforms it selects the cross-platform CPU `AwAuiVideoPresenter`.
- `AwAuiVideoPresenter` / `Nv12FrameConverter` — the cross-platform software-only renderer (NV12 to AwAUI `Bitmap`) used by `VideoView` on non-Windows platforms, and directly by hosts that forward frames themselves (for example HarmonyOS).

## How to use it

Configure the media services, then host the view in an AwAUI page:

```csharp
services.AddLingFanMedia()
    .AddFFmpeg(options => options.HardwareAcceleration = true)
    .AddD3D11Renderer()          // Windows shared D3D11 device for hardware frames
    // .AddMetalRenderer()       // macOS / iOS shared Metal device for hardware frames
    .AddAwAuiVideoRenderer()     // registers the AwAUI channel last so it is selected
    .AddSilentAudioOutput();

var provider = services.BuildServiceProvider();
var player = provider.GetRequiredService<IMediaPlayer>();
await player.OpenAsync(new FileMediaSource(path));

var videoView = new VideoView(provider, "player"); // "player" is an optional CSS class
videoView.Player = player;   // set on the AwAUI UI thread after OpenAsync
await player.PlayAsync();
```

The internal `GpuViewport` is sized and styled by CSS on the optional class (for example `height`, `border-radius`, `object-fit`). The page only needs to include the `VideoView` instance as a child; it does not wire viewport callbacks or frame events itself.

`VideoView` resolves `IVideoRendererFactory` registrations from the last to the first and attaches the first AwAUI-capable renderer. `AddAwAuiVideoRenderer()` is therefore called after other video renderer factories. On unmount the view unsubscribes from the player and releases its renderer; mounting the same instance again resolves a fresh renderer.

### Platform presentation paths

#### Windows

`AddAwAuiVideoRenderer()` chooses the implementation at runtime with `OperatingSystem.IsWindows()`. On Windows it needs `AddD3D11Renderer()` to provide the shared `IGpuDeviceContext` before the first frame is presented.

- **Hardware frames** (`IGpuTextureResource`, NV12/P010) are converted to BGRA on the shared D3D11 device with `ID3D11VideoProcessor::VideoProcessorBlt`, exported as a DXGI shared NT handle, imported by AwAUI (`GpuInteropFeature.ImportTexture`) and published with `GpuSurface.Present`. The CPU readback counter stays at zero on this path.
- **Software frames** (`SoftwareFrameResource`: NV12, YUV420P, BGRA32, RGBA32) are converted to an AwAUI `Bitmap` and published with `GpuSurface.PresentSoftwareFallback`.
- **Fallbacks**: when AwAUI uses its software rasterizer (`Interop == null`), when GPU interop capabilities are missing, or when a hardware frame cannot be exported, the renderer reads the frame back with `IGpuTextureResource.ReadbackToCpu` and publishes it as a bitmap. The counters expose each path separately.
- **Other platforms**: the registered `AwAuiVideoPresenter` accepts NV12 `SoftwareFrameResource` frames, converts them on the CPU and publishes them as AwAUI bitmaps. It provides the same `IAwAuiVideoRenderer` callbacks, so `VideoView` wiring is identical.

#### macOS and iOS

`AddAwAuiVideoRenderer()` also selects the Apple renderer at runtime when `OperatingSystem.IsMacOS()` or `OperatingSystem.IsIOS()`. Call `AddMetalRenderer()` with the Apple backend first; it registers the shared `IGpuDeviceContext` and the `IGpuFrameProducer` used by the VideoToolbox decoder.

- **Hardware frames** (`MetalIOSurfaceTextureResource`, NV12 or BGRA32) are drawn by a Metal shader into a fresh BGRA8 IOSurface on the GPU, then imported by AwAUI with `GpuInteropFeature.ImportTexture` (`ExternalGpuHandleKind.IOSurface`) and published with `GpuSurface.Present`. Each IOSurface is waited to command completion before handoff; `CpuReadbackFrames` stays at zero on this path.
- **Software frames** (`SoftwareFrameResource`) take the same CPU bitmap conversion as Windows and are published with `GpuSurface.PresentSoftwareFallback`.
- **Fallbacks**: with AwAUI's software rasterizer (`Interop == null`), without a Metal device context, or when the IOSurface export or import fails, hardware frames are read back with `IGpuTextureResource.ReadbackToCpu` and published as bitmaps.
- **Other platforms** (Linux, Android, etc.) still use `AwAuiVideoPresenter`, which accepts NV12 `SoftwareFrameResource` frames and publishes CPU bitmaps with the same `IAwAuiVideoRenderer` callbacks.

#### HarmonyOS / OpenHarmony

There is no platform-specific renderer for OpenHarmony: the OpenHarmony backend currently delivers CPU software frames in NV12 and has no GPU zero-copy path, so presentation uses the cross-platform `AwAuiVideoPresenter`. The `src/Tools/AwAUIProbe` NativeAOT shared library and its ArkTS `XComponent` HAP host show the wiring: `AwAUI.HarmonyOS` and `AwAUI.Rhi.Gles` host a `GpuViewport` whose `Surface` is the presenter's surface, and the player's `VideoFrameAvailable` callback calls `AwAuiVideoPresenter.TryPresent` directly. That probe uses the DevEco/hvigor toolchain rather than the `AwAUITools` hosts and has been run on the x86_64 emulator only.

### Direct frame forwarding

Hosts that own the frame loop can keep using `AwAuiVideoPresenter`:

```csharp
var presenter = new AwAuiVideoPresenter();
var viewport = new GpuViewport { Surface = presenter.Surface };
player.VideoFrameAvailable += frame => presenter.TryPresent(frame);
// Dispose the presenter when the page/player is torn down.
```

Both presenters never take ownership of `VideoFrame` instances. Bitmaps are retained for two published generations before an older one is released, so an in-flight paint never reads freed pixels.

## Design notes

- **Threading.** `IVideoRenderer.Present` runs on the playback pipeline thread and only performs GPU conversion or CPU bitmap preparation. AwAUI `GpuSurface` publishing and texture retirement happen on the UI thread through the viewport render tick.
- **AOT compatible.** No reflection or dynamic code.
- **No airspace.** Presentation happens inside AwAUI's own composition through `GpuViewport`, so UI layers can overlay the video without native child-window clipping.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for platform validation status.
