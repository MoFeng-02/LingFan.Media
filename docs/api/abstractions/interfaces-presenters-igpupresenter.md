---
title: "IGpuPresenter"
type: "interface"
namespace: "LingFan.Media.Presenters"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Presenters/IGpuPresenter.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuPresenter", "Initialize", "Present", "Clear", "Resize"]
lang: "en-US"
---
# IGpuPresenter

Source: [`IGpuPresenter.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Presenters/IGpuPresenter.cs)

Neutral video GPU rendering interface. Frames of `IVideoRenderer` (D3D11 / Vulkan / OpenGL / Metal, etc.).
Synthesize into the SwapChain window, decouple from specific UI frameworks (such as Avalonia).

## Declaration

```csharp
namespace LingFan.Media.Presenters;

public interface IGpuPresenter : IDisposable
```

## Remarks

**Differences from Avalonia's IVideoPresenter**: This interface does not include `Render(DrawingContext)`——
GPU compositing is done by `Present` (no airspace rendering), without the UI frame's DrawingContext.
Avalonia's `LingFan.Media.UI.Avalonia.IVideoPresenter` inherits this interface and supplements `Render`.

**Asynchronous Strategy**: Initialize / Present / Clear / Resize synchronous (GPU operations can await without I/O);
Dispose Synchronous Quick Release (renderer. Dispose is a fast COM call, not pseudo-asynchronous).

**Dependencies**: Only Abstractions(IRenderTarget / VideoFrame) + BCL. Zero UI frameworks, zero specific GPU type references.

**AOT Compatible**: Implementation should be a sealed class, non-reflective.

## Members

### Initialize

```csharp
void Initialize(IRenderTarget target);
```

Bind the render target (must be of Pointer type, carrying window HWND). UI thread call.

### Present

```csharp
void Present(VideoFrame frame);
```

Render one frame to the SwapChain window. Render thread call.

### Clear

```csharp
void Clear();
```

Clear the current screen. Render thread call.

### Resize

```csharp
void Resize(int width, int height, float scale);
```

Notify of size changes. UI thread call.
