# LingFan.Media.GPUShare.D3D11

D3D11 GPU interop primitives. NV12-to-RGBA conversion, texture copy and readback, shared-handle export, and adapter discovery.

## What it is

A low-level toolkit for moving decoded D3D11 textures around without a CPU round trip:

- `D3D11Nv12ToRgbaConverter` — video-processor conversion from NV12 to RGBA, the shader-free path for hardware decode output.
- `D3D11TextureCopy` / `D3D11TextureReadback` — device-to-device copy and readback for the cases where CPU access is genuinely needed.
- `D3D11Nv12SharedHandleExporter` — exports a texture as a shared NT handle so another device or process can open it.
- `D3D11StandaloneTextureResource` — an `IGpuTextureResource` wrapping a texture you own.
- `D3D11AdapterByGlRenderer` / `D3D11AdapterLuid` / `D3D11DecodeCapability` — adapter discovery and capability probing.

## How to use it

There is nothing to register. This is a support package used by the renderer and backend; reference it when you are writing D3D11 interop of your own.

```csharp
using var converter = new D3D11Nv12ToRgbaConverter(deviceHandle, contextHandle);

if (!converter.TryConvert(nv12Texture, 0, width, height,
                          out var rgbaSharedHandle, out var rgbaTexture, out var failure))
{
    // failure describes why the video processor rejected the conversion
}
```

## Design notes

- **No renderer dependency.** This package knows about D3D11, not about video pipelines; it can be used standalone.
- **Video processor over compute shader.** NV12 conversion goes through the D3D11 video processor, which is available on every Windows GPU and handles colour space correctly.
- **AOT compatible.** COM interop uses the shared vtable helper; no `ComImport`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the zero-copy matrix.
