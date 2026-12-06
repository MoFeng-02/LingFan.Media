# LingFan.Media.Renderers.OpenGL

The desktop OpenGL 3.3 renderer. WGL on Windows, EGL on Linux, with an optional shared-surface source for hosts that already own a GL context.

## What it is

Registering this package provides:

- `OpenGLRendererFactory` — creates renderers and owns the GL context.
- `IGpuDeviceContext` — the GL context, published through `IGlContext`.
- `IGpuFrameProducer` — hands decoded frames to the renderer.

`AddOpenGLSharedSurfaceSource()` additionally registers `ISharedGpuSurfaceSourceFactory`, which lets a host compositor open decoded textures on its own context.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddOpenGLRenderer()
        .AddOpenALOutput();
```

If you are embedding into an existing GL host:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddOpenGLRenderer()
        .AddOpenGLSharedSurfaceSource();
```

## Design notes

- **Desktop GL 3.3, not GLES.** For Android use `LingFan.Media.Renderers.OpenGLES` instead.
- **Context ownership.** The factory creates and owns the context; if you hand it an existing one, the host keeps ownership.
- **`EnableAutoBackendSelection`.** When that option is on and no `DefaultVideoRenderer` is set, this registration claims the default slot.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the backend matrix.
