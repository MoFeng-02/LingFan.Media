---
title: "ISharedGpuSurfaceSourceFactory"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Gpu/ISharedGpuSurfaceSource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ISharedGpuSurfaceSourceFactory", "HandleKind", "IsAvailable", "Create"]
lang: "en-US"
---
# ISharedGpuSurfaceSourceFactory

Source: [`ISharedGpuSurfaceSource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Gpu/ISharedGpuSurfaceSource.cs)

`ISharedGpuSurfaceSource` 的工厂（中立契约）。经 DI 注册多个实现，由消费方按「宿主合成器支持的句柄类型」挑选可用者。

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface ISharedGpuSurfaceSourceFactory
```

## Remarks

**注册即插拔**：每个 GPU 后端注册一个工厂；UI 层遍历 `IEnumerable<ISharedGpuSurfaceSourceFactory>`，选中第一个 `IsAvailable` 且句柄类型被宿主合成器支持的工厂，因此 UI 层不含「优先 D3D11 / 其次 Vulkan」这类硬编码分支。

**开箱即用原则**：`IsAvailable` 应为轻量判定（平台/DI 可用性），**不得**在此触碰原生资源；真正的设备/纹理创建延迟到 `Create`。

## Members

### HandleKind

```csharp
SharedGpuHandleKind HandleKind { get; }
```

Shared handle types produced by this factory (queries can be made without creating instances).

### IsAvailable

```csharp
bool IsAvailable { get; }
```

Is this adapter available in the current environment (platform matching, dependency ready). Lightweight determination, does not touch native resources.

### Create

```csharp
ISharedGpuSurfaceSource Create(SharedGpuAdapterIdentity? targetAdapter = null);
```

Create a shared surface source instance. The caller is responsible for releasing it.

**Parameters**

- `targetAdapter`: The physical GPU identity of the consumer (host compositor) (optional). Producers then select &lt;b&gt;the same physical equipment&lt;/b&gt; based on this,
If a match fails, &lt;see cref="NotSupportedException"/&gt; should be thrown to allow the caller to clean back to the next factory.
Empty means the consumer has not provided an identity, and producers choose according to their own preferences.

**Returns**: Shared surface source.
