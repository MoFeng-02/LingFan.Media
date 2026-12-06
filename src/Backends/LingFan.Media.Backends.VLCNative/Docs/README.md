# LingFan.Media.Backends.VLCNative

A self-written, Apache-2.0 P/Invoke binding for libvlc. Same engine as LibVLCSharp, without the LGPL obligation.

## What it is

This backend drives libvlc directly through a binding owned by this project. It replaces a LibVLCSharp-based backend for one specific reason: NativeAOT statically links every managed assembly into a single executable, which defeats the LGPL-2.1 shared-library exemption and pushes the obligation onto whoever ships the binary. An Apache-2.0 binding avoids that entirely.

Behaviour is aligned with the classic LibVLC backend: same decode and render model, same command-line options, same track and frame-capture logic. It delivers CPU frames through libvlc's video callbacks.

The package does **not** bundle the native libvlc binaries. Your application supplies them (for example through `VideoLAN.LibVLC.Windows`), and the library locates them at runtime by walking nearby directories with a bounded search.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddVLCNative(options =>
        {
            options.EnableHardwareDecoding = true;
            options.Headless = true;
        })
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

The package also offers a `services.AddVLCNative(VLCOptions)` overload if you are not using `MediaBuilder`.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `EnableHardwareDecoding` | `true` | Let libvlc use hardware decode when a display is present. |
| `Headless` | `true` | Use the dummy video output; suitable for off-screen work. |
| `AdditionalOptions` | `null` | Extra libvlc command-line arguments. |

## Design notes

- **`get_buffer() failed` in headless mode is expected.** With no display device, hardware surfaces cannot be mapped back to CPU memory, so FFmpeg logs the failure inside libvlc and VLC falls back to software decode. Frames still arrive as CPU BGRA. Do not "fix" this by disabling hardware decode — that would also remove real hardware decode in headed mode.
- **Positioned as a fallback.** The primary zero-copy paths are Media Foundation and FFmpeg; VLC is the works-out-of-the-box middle option.
- **AOT compatible.** `[LibraryImport]` only, no `DllImport`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the licensing rationale.
