---
title: "IRenderTargetRedrawRequest"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRenderTargetRedrawRequest.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IRenderTargetRedrawRequest", "RequestRedraw"]
lang: "en-US"
---
# IRenderTargetRedrawRequest

Source: [`IRenderTargetRedrawRequest.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRenderTargetRedrawRequest.cs)

Render the target's "request redraw" capability (optional contract).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IRenderTargetRedrawRequest
```

## Remarks

**Why is it an optional contract instead of being written directly into `IRenderTarget`**:
Only rendering targets where "content is actively written to the canvas by the renderer and require the host compositor to re-take a beat" require it
(For example, Android `TextureView`, Windows Win2D `CanvasControl`).
Off-screen targets and those driven by the renderer itself for redraw loops are unnecessary; adding a forced member to them forces meaningless empty implementations.

**Renderer-side usage**: After the renderer writes a frame and submits the buffer, it is called once to trigger the host's next move to the screen.
The renderer uses `target is IRenderTargetRedrawRequest` to self-report; if you don't recognize it, you skip it—
This way, no platform type appears in the renderer skeleton, following the up-screen boundary principle of "adapter stateless, capability self-reporting."

**Thread Model**: Implementation requires grouping calls into the host UI thread yourself; Repeated calls should be mergable by platform synthesis scheduling.

## Members

### RequestRedraw

```csharp
void RequestRedraw();
```

Request a redraw to trigger the host platform to bring the current canvas content to the next tap screen.
