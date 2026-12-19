# LingFan.Media.Presenters.OpenGL

The OpenGL GPU presenter for windowed video output.

## What it is

`OpenGLGpuPresenter` implements `IGpuPresenter` over the OpenGL renderer (desktop GL: WGL on Windows, EGL on Linux). `AddOpenGLPresenter()` registers `OpenGLGpuPresenterFactory` together with the OpenGL renderer factory, its `IGpuDeviceContext` and frame producer; registering the renderer separately is harmless.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddOpenGLPresenter()
        .AddOpenALOutput();
```

The presenter consumes an `IRenderTarget` whose handle is a pointer (for example an `HWND`). A `GpuRenderTarget` from `LingFan.Media.Presenters.Shared` can wrap such a handle.

## Design notes

- **Per-window renderer.** The OpenGL renderer is instance-scoped; the presenter owns the instance it creates and disposes it on release.
- **No UI dependency.** Handle discovery belongs to the host.
- **AOT compatible.** Factory delegates are explicit; no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported windowing systems.
