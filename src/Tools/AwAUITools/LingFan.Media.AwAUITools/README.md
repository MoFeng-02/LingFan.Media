# AwAUITools

Demonstration and verification tools for the AwAUI UI host on Windows, macOS, and iOS. They only wire DI and drive an automated playback/screenshot session; all integration logic lives in `LingFan.Media.UI.AwAUI`.

The shared project holds the options, `VideoPage`, and `ProbeSession`. Platform heads add only the host window/application entry and the platform media registrations. The reusable component is `VideoView`; the tools never implement a presenter or headless renderer.

## Heads

| Head | Project | Platform wiring |
| --- | --- | --- |
| Windows | `LingFan.Media.AwAUITools.Windows` | FFmpeg + D3D11 shared device + AwAUI renderer + `AwAUI.Desktop.Windows` |
| macOS | `LingFan.Media.AwAUITools.macOS` | Apple backend + Metal shared device + AwAUI renderer + CoreAudio + `AwAUI.Desktop.macOS` |
| iOS | `LingFan.Media.AwAUITools.iOS` | Apple backend + Metal + AwAUI iOS host + RemoteIO audio |

## Presentation paths covered

1. **Windows hardware zero-copy** — FFmpeg D3D11VA frames (NV12 / P010, 8-bit / 10-bit) are converted to BGRA on the shared D3D11 device with `ID3D11VideoProcessor::VideoProcessorBlt`, exported as a DXGI shared NT handle, imported by AwAUI (`GpuInteropFeature.ImportTexture`) and published with `GpuSurface.Present`.
2. **Apple hardware zero-copy** — VideoToolbox frames arrive as `MetalIOSurfaceTextureResource`; `AwAuiAppleVideoRenderer` draws them into a fresh BGRA8 IOSurface with Metal, then AwAUI imports that surface (`ExternalGpuHandleKind.IOSurface`) and publishes it with `GpuSurface.Present`. The CPU readback counter stays at zero on this path.
3. **Software fallback** — software frames (NV12, YUV420P, BGRA32, RGBA32) are converted to an AwAUI `Bitmap` and published with `GpuSurface.PresentSoftwareFallback`. When AwAUI uses its software rasterizer (`Interop == null`) or a hardware export fails, hardware frames are read back with `IGpuTextureResource.ReadbackToCpu` and published the same way.

## Run

### Windows

Requires Windows, the .NET 10 SDK, and the LGPL FFmpeg shared build under `ThirdParty/ffmpeg/*/bin`.

```powershell
dotnet run --project src/Tools/AwAUITools/LingFan.Media.AwAUITools.Windows/LingFan.Media.AwAUITools.Windows.csproj -c Release -- --duration 12 --shot-dir shots
```

### macOS

Requires macOS and the .NET 10 SDK. The project references `AwAUI.Desktop.macOS`; the package supplies the Cocoa/Metal window backend. No MoltenVK is needed.

```bash
dotnet run --project src/Tools/AwAUITools/LingFan.Media.AwAUITools.macOS/LingFan.Media.AwAUITools.macOS.csproj -c Debug -- --duration 35 --shot-dir ~/shots/awaui-macos
```

The first Metal command compilation on a virtualized GPU can take several seconds, so Apple runs default to 35 seconds. `--software` forces AwAUI's software rasterizer; on Apple it reads hardware frames back to bitmaps (CPU fallback).

### iOS

Requires the iOS workload and a booted simulator. Build for the simulator architecture, install the `.app`, then launch it with arguments:

```bash
dotnet build src/Tools/AwAUITools/LingFan.Media.AwAUITools.iOS/LingFan.Media.AwAUITools.iOS.csproj -c Debug -f net10.0-ios -r iossimulator-x64 -p:NuGetAudit=false
xcrun simctl install booted src/Tools/AwAUITools/LingFan.Media.AwAUITools.iOS/bin/Debug/net10.0-ios/iossimulator-x64/LingFan.Media.AwAUITools.iOS.app
xcrun simctl launch --console-pty booted com.companyname.lingfan.media.awauitools --duration 35
```

The iOS head uses the classic `UIApplicationDelegate` lifecycle (no `UIApplicationSceneManifest`). With AwAUI 0.2.26's scene delegate, returning foreground is delivered through `OnSurfaceRestored`, which invalidates AwAUI's GPU interop and leaves hardware frames on the CPU fallback path on the next run. The app-delegate lifecycle keeps the initial GPU interop valid for the probe.

#### x86_64 iOS simulator compatibility

AwAUI 0.2.26's Metal backend chooses `MTLStorageModeManaged` for external textures when `hasUnifiedMemory` is false, which is unsupported on iOS and trips a Metal assertion on the first hardware frame in the x86_64 simulator. It also crashes while serializing its Metal binary archive pipeline on this simulator. The iOS head applies two process-local workarounds before creating the AwAUI renderer:

- make the simulator Metal device report unified memory so AwAUI selects `MTLStorageModeShared`;
- reserve the `awaui-metal-cache` path as a file so AwAUI skips its binary archive.

These workarounds are probe-only and only run on `iossimulator-x64`. Real arm64 devices report unified memory and use the normal path.

## Options

| Option | Meaning |
| --- | --- |
| `--file <path>` | Media file; defaults to the bundled `sample2.mp4`. |
| `--duration <seconds>` | Playback window before stopping (default 12 on Windows, 35 on Apple). |
| `--no-hw` | Windows: ask FFmpeg for software decoding. Apple: force VideoToolbox software decoding and disable the zero-copy handoff, so frames arrive as software frames. |
| `--software` | Use AwAUI's software rasterizer instead of its D3D11/Metal GPU backend. |
| `--shot-dir <dir>` | Write `UIHost.CaptureSnapshot` PNGs (`<mode>-shot-1.png`, `<mode>-shot-2.png`, `<mode>-final.png`). |

The mode tag is built from the switches: `hw-gpu` (default), `sw-gpu` (`--no-hw`), `hw-softui` (`--software`), `sw-softui` (both). The `[PROBE] SUMMARY` line carries the counters read from `IAwAuiVideoStats`.

## Reading the counters

- `hardwareFrames` / `hardwareExported` / `gpuImportedPresented`: hardware texture frames seen, GPU exports succeeded (D3D11 shared NT handle or Apple BGRA IOSurface), frames imported by AwAUI and published. `pendingDropped` counts frames overwritten in the one-slot handoff before the next UI tick; `importFailures` / `hardwareExportFailures` should stay 0 on a healthy run.
- `softwareFrames` / `bitmapPresented`: CPU frames seen and bitmap presentations. `cpuReadbacks` is incremented only when a GPU frame is read back on the fallback path.
- A healthy hardware GPU run reports `hardwareFrames > 0`, `gpuImportedPresented > 0`, `bitmapPresented = 0`, `cpuReadbacks = 0`, `skipped = 0`, `importFailures = 0`, `hardwareExportFailures = 0`, and `awauiDegraded = 0`.
- A healthy software-decode run with the GPU AwAUI backend reports `softwareFrames > 0`, `bitmapPresented > 0`, `gpuImportedPresented = 0`, and `cpuReadbacks = 0`.
- With `--software` and hardware decoding, `cpuReadbacks` tracks `hardwareFrames` and `bitmapPresented > 0`: this is the documented CPU fallback, not the zero-copy path. Any readback failure is reported by `skipped` and `bitmapDecodeFailures`.

`awauiDegraded` counts AwAUI render-backend degradation reports. It must stay 0 for the hardware GPU path.

## Files

- `LingFan.Media.AwAUITools/` — shared options, `ProbeRuntime`, `VideoPage`, `ProbeSession`, and README.
- `LingFan.Media.AwAUITools.Windows/` — Windows DI/UI entry.
- `LingFan.Media.AwAUITools.macOS/` — macOS DI/UI entry.
- `LingFan.Media.AwAUITools.iOS/` — iOS DI/UI entry, `Info.plist`, and x86_64 simulator compatibility shims.

This tool is a verification harness only and is not packed into the NuGet packages. The reusable AwAUI integration — `VideoView`, the Windows/Apple renderers and `AddAwAuiVideoRenderer()` — lives in `src/UI/AwAUI/LingFan.Media.UI.AwAUI`.