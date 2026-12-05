---
title: "IRendererHealth"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRendererHealth.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IRendererHealth", "Unhealthy"]
lang: "en-US"
---
# IRendererHealth

Source: [`IRendererHealth.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Renderers/IRendererHealth.cs)

Renderer runtime health notification contract.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IRendererHealth
```

## Remarks

**用途**：渲染器可能在 `Attach` 成功、但运行期持续无法出画（如 Composition 合成器导入跨设备纹理失败）。此时若仍静默空白且不回退，宿主将失去可用出画路径。实现本接口的渲染器在持续失败时触发 `Unhealthy`，宿主据此把该渲染器移出候选链并重建回退链（如 Composition -&gt; Skia）。

**解耦**：定义在 Abstractions，UI 层（VideoView）只按契约订阅，不引用具体渲染器类型。

**触发条件**：本事件是**单次**信号——同一实例至多触发一次，实现须用原子闸门防止管线线程与 UI 线程并发重复触发。「连续失败」的阈值由实现自定，契约只要求判据是**连续**失败而非累计失败、且阈值大于等于 1：突发一次失败不应直接弃用渲染器。

**无恢复通道**：本契约不提供「恢复健康」的通知。宿主收到后应把该实例与其工厂类型一起移出候选链并回退到下一个渲染器；同一实例不会经本契约回到可用状态，也不得被重新启用。

**AOT 兼容**：仅声明事件，无反射。

## Members

### Unhealthy

```csharp
event Action? Unhealthy;
```

Triggered once when the renderer runtime is unhealthy (continuous failure to render).
Triggered by the renderer in the pipeline thread; The host must switch back to UI thread processing (rebuild the fallback chain) to avoid cross-thread control operations.
