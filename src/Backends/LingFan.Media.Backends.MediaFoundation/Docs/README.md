# LingFan.Media.Backends.MediaFoundation

The Windows-native backend, built on Media Foundation. Demuxing, video decoding with DXVA, and audio decoding without shipping a third-party engine.

## What it is

On Windows this is the lowest-dependency path: the platform already provides the demuxer and decoders, so no extra native library has to be deployed. Hardware decoding goes through DXVA and hands DXGI textures straight to a D3D11 renderer.

- Demuxer via the Media Foundation source reader.
- Video decoder with DXVA hardware acceleration.
- Audio decoder.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddMediaFoundation(options =>
        {
            options.EnableHardwareDecoding = true;
            options.EnableDxva = true;
        })
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

This backend is Windows-only. Registering it on another platform compiles but will not produce a working session — pair it with `AddFFmpeg()` for cross-platform builds and let fallback pick the right one.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `EnableHardwareDecoding` | `true` | Request hardware decode. |
| `EnableDxva` | `true` | Allow the DXVA path. |
| `EnableReaderDecodeFusion` | `true` | Let the source reader drive decoding directly. |

## Design notes

- **Zero-copy by construction.** DXVA surfaces are DXGI textures that a D3D11 renderer can sample without a copy.
- **No native redistribution.** Media Foundation ships with Windows, which is the main reason to prefer this backend there.
- **AOT compatible.** COM interop is done through the shared vtable helper, no `ComImport`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Windows backend comparison.
