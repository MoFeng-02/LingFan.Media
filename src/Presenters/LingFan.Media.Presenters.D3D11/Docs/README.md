# LingFan.Media.Presenters.D3D11

The D3D11 GPU presenter for windowed video output on Windows.

## What it is

`D3D11GpuPresenter` implements `IGpuPresenter` over the D3D11 renderer: it attaches the renderer to an `HWND` and presents decoded frames through the renderer's swap chain. `AddD3D11Presenter()` registers `D3D11GpuPresenterFactory` together with the D3D11 renderer factory and its shared `IGpuDeviceContext`; registering the renderer separately is harmless.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Presenter()
        .AddWasapiOutput();
```

The extension is also available on `IServiceCollection` as `AddD3D11Presenter()` for hosts that do not use `MediaBuilder`. The presenter consumes an `IRenderTarget` from `LingFan.Media.Presenters.Shared`; resolve the `HWND` in the host and pass it as a pointer target.

## Design notes

- **Shared device.** The presenter reuses the renderer's cached device and renderer instance; it does not create a second device.
- **No UI dependency.** Handle discovery belongs to the host; the presenter only requires a pointer-shaped target.
- **AOT compatible.** Factory delegates are explicit; no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported windowing systems.
