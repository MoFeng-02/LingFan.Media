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

中立的视频 GPU 呈现接口。将 `IVideoRenderer`（D3D11 / Vulkan / OpenGL / Metal 等）的帧
合成到窗口 SwapChain，与具体 UI 框架（Avalonia 等）解耦。

## Declaration

```csharp
namespace LingFan.Media.Presenters;

public interface IGpuPresenter : IDisposable
```

## Remarks

**与 Avalonia 的 IVideoPresenter 区别**：本接口不含 `Render(DrawingContext)`——
GPU 合成由 `Present` 完成（无空域渲染），无需 UI 框架的 DrawingContext。
Avalonia 的 `LingFan.Media.Avalonia.IVideoPresenter` 继承本接口并补充 `Render`。

**异步策略**：Initialize / Present / Clear / Resize 同步（GPU 操作无 I/O 可 await）；
Dispose 同步快速释放（renderer.Dispose 为快速 COM 调用，非伪异步）。

**依赖**：仅 Abstractions（IRenderTarget / VideoFrame）+ BCL。零 UI 框架、零具体 GPU 类型引用。

**AOT 兼容**：实现应为 sealed 类，无反射。

## Members

### Initialize

```csharp
void Initialize(IRenderTarget target);
```

绑定渲染目标（必须是 Pointer 类型，携带窗口 HWND）。UI 线程调用。

### Present

```csharp
void Present(VideoFrame frame);
```

呈现一帧到窗口 SwapChain。渲染线程调用。

### Clear

```csharp
void Clear();
```

Clear the current screen. Render thread call.

### Resize

```csharp
void Resize(int width, int height, float scale);
```

通知尺寸变化。UI 线程调用。
