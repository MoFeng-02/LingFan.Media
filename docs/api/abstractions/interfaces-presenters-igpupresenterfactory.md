---
title: "IGpuPresenterFactory"
type: "interface"
namespace: "LingFan.Media.Presenters"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Presenters/IGpuPresenterFactory.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuPresenterFactory", "Create", "PresenterType"]
lang: "en-US"
---
# IGpuPresenterFactory

Source: [`IGpuPresenterFactory.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Presenters/IGpuPresenterFactory.cs)

GPU 呈现器工厂。供宿主通过 DI 注册/替换默认 `IGpuPresenter` 实现（如 D3D11GpuPresenter）。

## Declaration

```csharp
namespace LingFan.Media.Presenters;

public interface IGpuPresenterFactory
```

## Remarks

**匹配机制**：VideoView 按工厂的 `PresenterType`（Type 对象）匹配已注册工厂，
无需编译期引用具体 GPU 项目（如 LingFan.Media.Presenters.D3D11），符合依赖倒置。

**异步策略**：纯工厂方法，无 I/O。

**AOT 兼容**：实现应为 sealed 类。

## Members

### Create

```csharp
IGpuPresenter Create();
```

创建 GPU 呈现器实例。

### PresenterType

```csharp
Type PresenterType { get; }
```

此工厂创建的 Presenter 类型。供 VideoView 按 RendererType（Type 对象）匹配。
