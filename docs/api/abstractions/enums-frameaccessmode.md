---
title: "FrameAccessMode"
type: "enum"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Enums/FrameAccessMode.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["FrameAccessMode", "ReadOnlyBorrow", "OwnedTransfer", "SharedReference"]
lang: "en-US"
---
# FrameAccessMode

Source: [`FrameAccessMode.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Enums/FrameAccessMode.cs)

Frame access mode (neutral enumeration). Declare access rights and release responsibilities for the current frame wrapper or export handle.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public enum FrameAccessMode
```

## Remarks

`ReadOnlyBorrow`：提供方（管线/源）释放，不可跨线程或跨调用持有，回调返回或下一次写入后失效——只读消费回调的入参。

`OwnedTransfer`：当前持有者释放，单所有者内可跨调用持有，Dispose 后失效——管线主干帧与导入源的寿命钉扎。

`SharedReference`：各持有者各还一份引用，可跨线程持有，最后一份 Release 后底层资源才释放——Clone 产物、Retain 钉扎中的帧、带寿命钉扎的出口描述符。

ReadOnlyBorrow 不获得延寿权；延长寿命必须走显式 Retain/Clone 通道。

## Values

| Value | Description |
| --- | --- |
| `ReadOnlyBorrow` | Read-only borrowing: read-only, synchronous copying, no release, no cross-call holding; The provider reclaimed the resource after a callback return or the next write. |
| `OwnedTransfer` | Ownership transfer: The current holder is the sole owner and must be released when used up; Release cascaded underlying resources (when no other references exist). |
| `SharedReference` | Shared references: underlying resources are pinned by reference counting, and current holders hold one copy; Only after using up and releasing one's own share does the last portion of resources truly unleash. |
