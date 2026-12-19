# LingFan.Media.Presenters.Shared

Render-target helpers shared by the GPU presenter packages.

## What it is

- `GpuRenderTarget` — wraps a pointer-sized native window handle (for example an `HWND`) as an `IRenderTarget` for `IGpuPresenter.Initialize`.
- `ResizedRenderTarget` — replaces a target's dimensions and scale while keeping its original handle shape and type, used when a presenter rebuilds a swap chain.

The presenter contracts (`IGpuPresenter`, `IGpuPresenterFactory`) live in `LingFan.Media.Abstractions`, in the same `LingFan.Media.Presenters` namespace.

## Which package do I need?

Pick the presenter for the graphics API you present with:

- `LingFan.Media.Presenters.D3D11`
- `LingFan.Media.Presenters.OpenGL`
- `LingFan.Media.Presenters.Vulkan`
- `LingFan.Media.Presenters.Metal`

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported windowing systems.
