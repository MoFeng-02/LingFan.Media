# LingFan.Media.Renderers.Shared

Shared renderer building blocks: the GL context contract and the window-handle DTOs that cross the platform boundary.

## What it is

- `IGlContext` — the minimal GL context contract a renderer needs.
- `RenderContext` — an `IGpuDeviceContext` implementation that carries the API type, the shared device, the shared physical device, and the video queue family.
- `X11WindowHandle` — `nint Display`, `nint Window`.
- `WaylandWindowHandle` — `nint Display`, `nint Surface`.

## How to use it

There is nothing to register. This is a support package; reference it when you are writing a renderer or a presenter that needs the same primitives.

```csharp
var handle = new X11WindowHandle(display, window);
```

## Design notes

- **Handles stay out of the contract layer.** `X11WindowHandle` and `WaylandWindowHandle` are plain `nint` pairs and deliberately live here rather than in Abstractions, so the contract layer never has to know about a windowing system.
- **`RenderContext` is the neutral carrier.** It lets a renderer publish its device without exposing a concrete API type.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the layer diagram.
