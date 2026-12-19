# LingFan.Media.Platforms.Windows

Windows implementation of the `IPlatformServices` contract from `LingFan.Media.Abstractions`.

## What it is

`WindowsPlatformServices` reports the Windows platform identity and its hardware-decode / GPU-interop capability flags.

## Design notes

- **Factory seams are placeholders.** `CreateHardwareDecoder` and `GetGPUContext` throw `NotSupportedException`. Hardware decoding on Windows is provided by the FFmpeg D3D11VA path in `LingFan.Media.Backends.FFmpeg`; GPU contexts are created by the D3D11 renderer.
- **Runtime-gated.** Reference this package only from code that runs on Windows.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
