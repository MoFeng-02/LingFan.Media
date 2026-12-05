---
title: "SharedGpuSourcePolicy"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Gpu/SharedGpuSourcePolicy.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["SharedGpuSourcePolicy"]
lang: "en-US"
---
# SharedGpuSourcePolicy

Source: [`SharedGpuSourcePolicy.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Gpu/SharedGpuSourcePolicy.cs)

Shared surface source selection strategy (host layer setting, module layer consumption only): When multiple available shared surface sources exist in the same environment
(For example, on Android, Vulkan sources coexist with OpenGL sources), the **host** declares the preferred handle form according to its rendering backend,
Each factory reported `IsAvailable` accordingly.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public static class SharedGpuSourcePolicy
```

## Remarks

**为什么需要**：源的选择发生在挂载期，而宿主渲染后端（Vulkan / OpenGL ES / 软件）
只有宿主自己知道；渲染期才发现不匹配会形成死锁——源不可用却不报错，既不渲染也不失败，更不会回退。
因此把选型决策前置到宿主，从结构上避开该死锁。

**默认值**：`null` = 不干预（各工厂按平台默认自报）。

## Members

### PreferredKind

```csharp
public static SharedGpuHandleKind? PreferredKind;
```

Shared surface handle form preferred by the host; `null` means no intervention (platform default).

Cross-thread read/write scripture `Volatile` (write once during host startup, read by rendering/pipeline threads).
