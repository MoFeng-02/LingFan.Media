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

**为什么是可选契约而不写进 `IRenderTarget`**：只有「内容由渲染器主动写入画布、需要宿主合成器再刷一拍」的渲染目标才需要它（例如 Android 的 `TextureView`、Windows 的 Win2D `CanvasControl`）。离屏目标、由渲染器自己驱动重绘循环的目标都不需要，给它们加强制成员只会强迫出无意义的空实现。

**渲染器侧的用法**：渲染器写完一帧、提交缓冲之后调用一次，触发宿主下一拍上屏。渲染器用 `target is IRenderTargetRedrawRequest` 能力自报，认不出就跳过——渲染器骨架里因此不出现任何平台类型，符合「适配器无状态、能力自报」的上屏边界原则。

**线程模型**：实现须自行把调用编组到宿主 UI 线程；重复调用应可由平台合成调度合并。

## Members

### RequestRedraw

```csharp
void RequestRedraw();
```

Request a redraw to trigger the host platform to bring the current canvas content to the next tap screen.
