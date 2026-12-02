---
title: "IShareableFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IShareableFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IShareableFrameResource", "TryRetain", "Release"]
lang: "zh-CN"
---
# IShareableFrameResource

源码: [`IShareableFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IShareableFrameResource.cs)

可共享帧资源（可选能力接口）。实现本接口的帧资源支持引用计数延长寿命，
是帧层 Retain 与 Clone 操作的底层原语。
消费方以 pattern matching 探测本接口；未实现即不支持共享，须走深拷贝或同步拷贝。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IShareableFrameResource : IFrameResource
```

## 备注

计数语义：创建时计数为 1（创建者持有）；TryRetain 成功加一；
Release 减一；计数归零时释放底层资源（含挂接的寿命钉扎所有者）。

Dispose 等价于释放创建者持有的那一份引用（幂等）；
仍有其他引用时底层资源不释放，最后一份 Release 时才真正释放。

寿命钉扎复用导入源 LifetimeOwner 范式：资源把导入期钉扎所有者挂接在自身寿命上，
计数归零释放时一并 Dispose 该所有者；不发明第二套寿命机制。

线程：TryRetain 与 Release 必须可从任意线程调用（原子计数）。

异步策略：纯内存原子操作，同步，不补异步签名。

## 成员

### TryRetain

```csharp
bool TryRetain();
```

尝试增加一份引用。资源已释放或不可共享时返回 false（不假绿）。

### Release

```csharp
bool Release();
```

释放一份引用。计数归零时释放底层资源。必须与成功 TryRetain 或创建配对。已释放返回 false。
