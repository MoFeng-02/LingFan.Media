# LingFan.Media.Platforms

Runtime operating-system detection for LingFan.Media.

## What it is

`PlatformDetector` reports the running platform and exposes per-platform predicates. `Detect()` returns Windows, Linux, OSX, Android, iOS, MacCatalyst, Browser, OpenHarmony or Unknown.

The `IPlatformServices` contract lives in `LingFan.Media.Abstractions`. Its per-OS implementations are separate packages:

| Package | Contents |
| --- | --- |
| `LingFan.Media.Platforms.Windows` | Windows platform services |
| `LingFan.Media.Platforms.Linux` | Linux platform services and `AddVaApi()` |
| `LingFan.Media.Platforms.MacOS` | macOS platform services |
| `LingFan.Media.Platforms.IOS` | iOS platform services |
| `LingFan.Media.Platforms.Android` | Android platform services and `ANativeWindow` interop helpers |
| `LingFan.Media.Platforms.OpenHarmony` | OpenHarmony platform services |

## Design notes

- **OpenHarmony is not Linux.** NativeAOT OpenHarmony builds report `linux-musl-*` and `OperatingSystem.IsLinux()` is true there. `PlatformDetector.IsOpenHarmony` first reads the application switch `LingFan.Media.Platforms.IsOpenHarmony`; when the switch is not configured it probes, on Linux only, for the `OH_AVFormat_Create` export in `libnative_media_core.so` or the `OH_LOG_Print` export in `libhilog_ndk.z.so` (first access, result cached). `Detect()` and `IsLinux` exclude OpenHarmony.
- **Trimming the detector.** `IsOpenHarmony` is a feature-switch definition. Set an application-level `RuntimeHostConfigurationOption` with `Trim="true"` to turn it into a trim-time constant: `true` for OpenHarmony publishes, `false` for trimmed desktop Linux publishes. The repository's OpenHarmony NativeAOT targets set it to `true`. Without the option the runtime probe stays active and behavior is unchanged.
- **No registrar is required.** `AddLingFanMedia()` does not pick or register a platform implementation. Reference the package for the target OS directly.
- **Capability queries only.** `IPlatformServices` reports platform-level decode and GPU-interop paths. Decoders, renderers and GPU contexts are created by their dedicated backend and renderer registration APIs, not by this interface.
- **No `#if` in shared code.** Platform differences stay in the per-OS packages.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
