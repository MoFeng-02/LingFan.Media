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

GPU renderer factory. For host implementation via DI registration/replacement of the default `IGpuPresenter` (e.g., D3D11GpuPresenter).

## Declaration

```csharp
namespace LingFan.Media.Presenters;

public interface IGpuPresenterFactory
```

## Remarks

**Matching Mechanism**: VideoView matches registered factories based on the factory's `PresenterType` (Type object),
There is no need to reference specific GPU projects at compile time (e.g., LingFan.Media.Presenters.D3D11), which complies with dependency inversion.

**Asynchronous Strategy**: Pure factory approach, no I/O.

**AOT Compatible**: The implementation should be a sealed class.

## Members

### Create

```csharp
IGpuPresenter Create();
```

Create a GPU renderer instance.

### PresenterType

```csharp
Type PresenterType { get; }
```

The Presenter type created by this factory. For VideoView to match by RendererType (Type object).
