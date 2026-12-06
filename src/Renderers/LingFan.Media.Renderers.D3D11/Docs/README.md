# LingFan.Media.Renderers.D3D11

The D3D11 video renderer for Windows. Samples hardware-decoded frames as DXGI textures, with a shared-surface path for hosts that composite on their own device.

## What it is

Registering this package provides:

- `D3D11RendererFactory` — creates renderers, owns the device, and serves as the single source of truth for the GPU context.
- `IGpuDeviceContext` — the D3D11 device and immediate context, so decoders can target it.
- `ISharedGpuSurfaceSourceFactory` — opens decoded textures on another device, which is what a host compositor needs.

Frames arrive either as CPU buffers or as `ID3D11Texture2D`. In the texture case no copy happens between decode and sample.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

Registration order relative to the backend does not matter: the decoder resolves the GPU context from the container when a session opens.

If you need the device directly:

```csharp
var context = provider.GetRequiredService<IGpuDeviceContext>();
var device = (ID3D11Device)context.SharedDevice;
```

## Design notes

- **One concrete singleton, several contracts.** `D3D11RendererFactory` is registered as itself and the other registrations are derived from it. Never register `IVideoRendererFactory` with a concrete type directly: the last renderer to register wins, and a cast back to your factory would throw.
- **`EnableAutoBackendSelection`.** When that option is on and no `DefaultVideoRenderer` is set, this registration claims the default slot.
- **Windows only.** The package targets `net10.0` but the factory requires Windows at runtime.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the zero-copy matrix.
