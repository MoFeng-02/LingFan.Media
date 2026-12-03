---
title: "IRenderTargetRedrawRequest"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRenderTargetRedrawRequest.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IRenderTargetRedrawRequest", "RequestRedraw"]
lang: "zh-CN"
---
# IRenderTargetRedrawRequest

源码: [`IRenderTargetRedrawRequest.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRenderTargetRedrawRequest.cs)

渲染目标的「请求重绘」能力（可选契约）。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IRenderTargetRedrawRequest
```

## 备注

**为什么是可选契约而不是直接写进 `IRenderTarget`**：
只有「内容由渲染器主动写入画布、需要宿主合成器再刷一拍」的渲染目标才需要它
（例如 Android 的 `TextureView`、Windows 的 Win2D `CanvasControl`）。
离屏目标、由渲染器自己驱动重绘循环的目标都不需要，给它们加一个强制成员会强迫出无意义的空实现。

**渲染器侧的用法**：渲染器写完一帧、提交缓冲之后调用一次，触发宿主下一拍上屏。
渲染器用 `target is IRenderTargetRedrawRequest` 能力自报，认不出就跳过——
这样渲染器骨架里不出现任何平台类型，符合「适配器无状态、能力自报」的上屏边界原则。

**线程模型**：实现须自行把调用编组到宿主 UI 线程；重复调用应可由平台合成调度合并。

## 成员

### RequestRedraw

```csharp
void RequestRedraw();
```

请求一次重绘，触发宿主平台在下一拍上屏当前画布内容。
