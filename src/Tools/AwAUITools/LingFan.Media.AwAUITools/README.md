# AwAUITools

Demonstration and verification tools for the AwAUI UI host on Windows, macOS, iOS, Android, and Linux. They only wire DI and drive an automated playback/screenshot session; all integration logic lives in `LingFan.Media.UI.AwAUI`.

The shared project holds the options, `VideoPage`, and `ProbeSession`. Platform heads add only the host window/application entry and the platform media registrations. The reusable component is `VideoView`; the tools never implement a presenter or headless renderer.

## Heads

| Head | Project | Platform wiring |
| --- | --- | --- |
| Windows | `LingFan.Media.AwAUITools.Windows` | FFmpeg + D3D11 shared device + AwAUI renderer + `AwAUI.Desktop.Windows` |
| macOS | `LingFan.Media.AwAUITools.macOS` | Apple backend + Metal shared device + AwAUI renderer + CoreAudio + `AwAUI.Desktop.macOS` |
| iOS | `LingFan.Media.AwAUITools.iOS` | Apple backend + Metal + AwAUI iOS host + RemoteIO audio |
| Android | `LingFan.Media.AwAUITools.Android` | MediaCodec + AwAUI GLES host + AwAUI renderer + silent audio |
| Linux | `LingFan.Media.AwAUITools.Linux` | FFmpeg VAAPI + LingFan Vulkan shared surface + AwAUI Vulkan host + AwAUI renderer + silent audio |

## Presentation paths covered

1. **Windows hardware zero-copy** — FFmpeg D3D11VA frames (NV12 / P010, 8-bit / 10-bit) are converted to BGRA on the shared D3D11 device with `ID3D11VideoProcessor::VideoProcessorBlt`, exported as a DXGI shared NT handle, imported by AwAUI (`GpuInteropFeature.ImportTexture`) and published with `GpuSurface.Present`.
2. **Apple hardware zero-copy** — VideoToolbox frames arrive as `MetalIOSurfaceTextureResource`; `AwAuiAppleVideoRenderer` draws them into a fresh BGRA8 IOSurface with Metal, then AwAUI imports that surface (`ExternalGpuHandleKind.IOSurface`) and publishes it with `GpuSurface.Present`. The CPU readback counter stays at zero on this path.
3. **Android hardware zero-copy** — MediaCodec hardware decoder output goes through the GLES/EGL bridge into an RGBA `AHardwareBuffer`; `AwAuiAndroidVideoRenderer` retains it, imports it with `GpuInteropFeature.ImportTexture(ExternalGpuHandleKind.HardwareBuffer)` and publishes it with `GpuSurface.Present` on AwAUI's GLES backend.
4. **Linux hardware zero-copy** — FFmpeg VAAPI frames are imported into Vulkan and converted to RGBA on the GPU; the LingFan shared-surface source copies them into three rotating exportable images without external semaphores, and `AwAuiLinuxVideoRenderer` imports their opaque FDs through AwAUI's Vulkan `GpuInteropFeature`. A renderer gate admits the next write only after the AwAUI device has finished sampling the previous frame; after the first sampled submission the renderer waits for device idle and replaces the surface frame with a callback-free snapshot, so later UI redraws stay stable. `GpuSurface.Present` uses `ExternalGpuSyncKind.ImplicitSameQueue`; no CPU readback occurs.
5. **Software fallback** — software frames (NV12, YUV420P, BGRA32, RGBA32) are converted to an AwAUI `Bitmap` and published with `GpuSurface.PresentSoftwareFallback`. When AwAUI uses its software rasterizer (`Interop == null`) or a hardware export fails, Windows/Apple hardware frames are read back with `IGpuTextureResource.ReadbackToCpu` and published the same way. Android and Linux have no hardware-frame CPU readback: use software decoding when AwAUI runs on its software rasterizer.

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

### Android

Requires the Android workload and an API 26+ emulator/device with a working GLES backend. The probe builds for x86_64; install the signed APK, then launch the exported activity. The launcher component can be resolved with `adb shell cmd package resolve-activity --brief com.companyname.lingfan.media.awauitools`.

```bash
dotnet build src/Tools/AwAUITools/LingFan.Media.AwAUITools.Android/LingFan.Media.AwAUITools.Android.csproj -c Debug -f net10.0-android
adb install -r src/Tools/AwAUITools/LingFan.Media.AwAUITools.Android/bin/Debug/net10.0-android/com.companyname.lingfan.media.awauitools-Signed.apk
adb shell am start -n <package>/<activity>
```

Pass extras to `am start` to select the mode: `--es mode sw` forces the software decoder and CPU frames; `--es backend software` selects AwAUI's software rasterizer; `--es duration 12` sets the playback window; `--es file /path/on/device.mp4` overrides the bundled `sample.mp4`. The default is `hw-gpu`. Combining zero-copy hardware frames with AwAUI's software rasterizer cannot display video on Android; use `--es mode sw --es backend software` for that backend.

### Linux

Requires a Linux desktop session with a Vulkan-capable GPU and the .NET 10 SDK. The FFmpeg Linux shared libraries and `libva` are copied from `ThirdParty/ffmpeg` and `ThirdParty/va` on Linux builds. Device selection follows the standard discrete → integrated → virtual → CPU order by default. A hybrid-GPU machine using VAAPI zero-copy must make both Vulkan clients use the VAAPI adapter (for example an Intel iGPU): constrain the Vulkan loader to that adapter's ICD (for example `VK_ICD_FILENAMES`) before startup, and optionally set `LINGFAN_VULKAN_ADAPTER` for LingFan's own preference.

```bash
dotnet run --project src/Tools/AwAUITools/LingFan.Media.AwAUITools.Linux/LingFan.Media.AwAUITools.Linux.csproj -c Release -- --duration 12 --shot-dir ~/shots/awaui-linux
```

On a hybrid-GPU machine, enable VAAPI zero-copy on the integrated GPU with an explicit preference, for example:

```bash
VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/intel_icd.json \
LINGFAN_VULKAN_ADAPTER=vendor:0x8086 \
  dotnet run --project src/Tools/AwAUITools/LingFan.Media.AwAUITools.Linux/LingFan.Media.AwAUITools.Linux.csproj -c Release -- --duration 12 --shot-dir ~/shots/awaui-linux
```

`LINGFAN_VULKAN_ADAPTER` accepts `uuid:<32 hex digits>`, `vendor:<hex vendor id>`, or a device-name substring (`name:` prefix optional). The probe selects AwAUI's Vulkan backend (`AWAUI_RENDERER=vulkan`) and does not change AwAUI's default Vulkan adapter choice; both Vulkan clients see the ICDs exposed by the Vulkan loader. `--no-hw` selects software decoding and the CPU bitmap fallback. `--software` selects AwAUI's software rasterizer; combining it with hardware VAAPI frames cannot display because Vulkan shared-surface frames have no CPU readback, so use `--no-hw --software` for that backend class.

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
| `--no-hw` | Ask FFmpeg for software decoding (Apple: force VideoToolbox software decoding and disable the zero-copy handoff); frames arrive as software frames. |
| `--software` | Use AwAUI's software rasterizer instead of its D3D11/Metal/Vulkan GPU backend. |
| `--shot-dir <dir>` | Write `UIHost.CaptureSnapshot` PNGs (`<mode>-shot-1.png`, `<mode>-shot-2.png`, `<mode>-final.png`). |

Android takes the same mode choices through intent extras: `mode=sw` (`--no-hw`), `backend=software` (`--software`), plus `duration=<seconds>` and `file=<device path>`. It always uses the bundled `sample.mp4` copied from the APK asset unless `file` is provided.

The mode tag is built from the switches: `hw-gpu` (default), `sw-gpu` (`--no-hw`), `hw-softui` (`--software`), `sw-softui` (both). The `[PROBE] SUMMARY` line carries the counters read from `IAwAuiVideoStats`.

## Reading the counters

- `hardwareFrames` / `hardwareExported` / `gpuImportedPresented`: hardware texture frames seen, GPU exports succeeded (D3D11 shared NT handle, Apple BGRA IOSurface, or Linux shared-surface descriptor), frames presented through an imported AwAUI GPU texture. `pendingDropped` counts frames overwritten in the one-slot handoff before the next UI tick; `importFailures` / `hardwareExportFailures` should stay 0 on a healthy run.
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
- `LingFan.Media.AwAUITools.Android/` — Android DI/UI entry, manifest, LogCat provider, and bundled sample asset.
- `LingFan.Media.AwAUITools.Linux/` — Linux DI/UI entry and bundled FFmpeg/libva deployment.

This tool is a verification harness only and is not packed into the NuGet packages. The reusable AwAUI integration — `VideoView`, the Windows/Apple renderers and `AddAwAuiVideoRenderer()` — lives in `src/UI/AwAUI/LingFan.Media.UI.AwAUI`.
