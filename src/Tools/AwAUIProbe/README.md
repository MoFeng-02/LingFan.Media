# AwAUIProbe

A HarmonyOS NEXT probe that plays `m1.mp4` through LingFan.Media and renders the video inside an AwAUI `GpuViewport` hosted by an ArkTS `XComponent` + OpenGL ES surface. It validates AwAUI as the third supported UI host alongside Avalonia and MAUI.

## Playing pipeline

- `Native/LingFanPlayback.cs` opens `m1.mp4` with `AddLingFanMedia().AddOpenHarmony().AddHeadlessRenderer().AddOHAudioOutput()`, in real-time mode.
- `src/UI/AwAUI/LingFan.Media.UI.AwAUI` (`AwAuiVideoPresenter` + `Nv12FrameConverter`) converts each software NV12 `VideoFrame` into an RGBA8888 AwAUI `Bitmap` and publishes it through `GpuSurface.PresentSoftwareFallback`.
- `Native/VideoPage.cs` binds the presenter's surface to a `GpuViewport` with rounded corners and `object-fit: contain`, shown beneath the page header and footer.
- `App/entry/src/main/ets/pages/Index.ets` copies the bundled rawfile `m1.mp4` into the app sandbox once before playback starts.

## Layout

- `Native/` — .NET 10 NativeAOT shared library (`libAwAUIProbe.so`) built with the repository's `Targets/OpenHarmony/OpenHarmonyAot.targets`. It references the AwAUI packages (`AwAUI`, `AwAUI.Markup`, `AwAUI.HarmonyOS`, `AwAUI.Rhi.Gles`), the LingFan OpenHarmony backend / OHAudio output / headless renderer, and `LingFan.Media.UI.AwAUI`.
- `App/` — ArkTS Stage-model HAP host. `entry/src/main/cpp/awaui_ohos_napi.cpp` is the N-API bridge, `entry/src/main/ets/` contains `EntryAbility` and the `XComponent` page, and `entry/src/main/cpp/CMakeLists.txt` links the NativeAOT library.

## Build

### 1. Stage the test media

Copy `Resources/Video/m1.mp4` to `src/Tools/AwAUIProbe/App/entry/src/main/resources/rawfile/m1.mp4`. The rawfile directory is ignored by git.

### 2. Native shared library

Set `OHOS_NDK_HOME` to the OpenHarmony NDK root (or pass `-p:OhosNdkRoot=<ndk>`), and add the NDK `llvm/bin` directory to `PATH`:

```powershell
dotnet publish src/Tools/AwAUIProbe/Native/AwAUIProbe.csproj -c Release -r linux-musl-x64
```

Copy `Native/bin/Release/net10.0/linux-musl-x64/publish/AwAUIProbe.so` to `App/entry/libs/x86_64/libAwAUIProbe.so`. For an arm64 build use `-r linux-musl-arm64` and `App/entry/libs/arm64-v8a/`.

### 3. HAP

Run hvigor from the `App/` directory with DevEco Studio's toolchain on `PATH`:

```powershell
$env:DEVECO_SDK_HOME = '<DevEco Studio>/sdk'
$env:JAVA_HOME = '<DevEco Studio>/tools/jbr'
$env:PATH = "<DevEco Studio>/tools/node;<DevEco Studio>/tools/jbr/bin;$env:PATH"
node '<DevEco Studio>/tools/hvigor/bin/hvigorw.js' --mode module -p product=default -p buildMode=debug assembleHap --no-daemon
```

The output is `App/entry/build/default/outputs/default/entry-default-unsigned.hap`. Install and start it:

```powershell
hdc install -r App/entry/build/default/outputs/default/entry-default-unsigned.hap
hdc shell aa start -a EntryAbility -b com.lingfan.awauiprobe
```

`App/entry/build-profile.json5` builds both `arm64-v8a` (device) and `x86_64` (emulator). Stage the matching native library for each ABI before assembling the HAP. So far only the x86_64 emulator path has been run.

## Notes

- The host uses `XComponent` with OpenGL ES through `AwAUI.Rhi.Gles`, not the Vulkan surface path.
- `AppEntry` selects `PreferHostVSync` on its host bridge and delivers frame ticks asynchronously through the platform dispatcher, bypassing AwAUI's default `OH_DisplaySoloist` frame clock for continuous video repaint.
- This release uses the CPU fallback path (`PresentSoftwareFallback`). GPU texture import (`GpuInteropFeature.ImportTexture` / `GpuSurface.Present` with `OnConsumed`) is the zero-copy follow-up.
- Real-device seccomp workaround: `Native/Interop/ohos_seccompfix.c` (AwAUI, MIT) is compiled for the target triple and linked into the final library through the optional `OhosSeccompFixSource` hook in `Targets/OpenHarmony/OpenHarmonyAot.targets`. It interposes `syscall()` to return `ENOSYS` for sandbox-blocked probe syscalls (`get_mempolicy`, `mbind`, `set_mempolicy`, `rseq`, `clone3`, `close_range`). The compile step invokes `clang` from `PATH`, so the NDK `llvm/bin` directory must be on `PATH` when publishing. Emulator regression passed; real-device behavior is not yet verified.

The NAPI bridge, `EntryAbility.ets` and `Index.ets` are adapted from the AwAUI HarmonyOS app template. See `THIRD_PARTY_NOTICES.txt` for the AwAUI MIT license.
