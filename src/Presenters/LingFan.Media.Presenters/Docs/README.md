# LingFan.Media.Presenters

GPU presenters for windowed output. A presenter takes the decoded frame and puts it on a window surface — the step between "we have a texture" and "the user sees it".

## What it is

Registering this package gives you a presenter per GPU API, each self-contained:

- `AddD3D11Presenter()` — Windows. Swaps the D3D11 texture chain to an `HWND`.
- `AddVulkanPresenter()` — Vulkan swapchain presentation.
- `AddOpenGLPresenter()` — GL/EGL window surface presentation.

Each also registers `IGpuPresenterFactory`, so a host can create a presenter without knowing the concrete type.

The contract is `IGpuPresenter`: `Initialize(IRenderTarget)`, `Present(VideoFrame)`, `Clear()`, `Resize(int, int, float)`. All synchronous — presentation runs on the render thread and must not be async.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddD3D11Presenter()
        .AddWasapiOutput();
```

Each presenter extension is self-contained: it registers the renderer factory it needs as well, so calling `AddD3D11Renderer()` first is optional. Registering both is harmless — the factory is a singleton either way.

`AddGpuPresenter()` on `IServiceCollection` is also available when you are not using `MediaBuilder`.

## Design notes

- **Self-contained registrations.** Calling a presenter extension twice is harmless; it will not produce duplicate factories.
- **Device sharing.** A presenter shares the renderer's device rather than creating its own, which is what keeps the zero-copy path intact.
- **Metal lives in its own package.** See `LingFan.Media.Presenters.Metal`.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported windowing systems.
