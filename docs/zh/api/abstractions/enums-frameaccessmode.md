---
title: "FrameAccessMode"
type: "enum"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Enums/FrameAccessMode.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["FrameAccessMode", "ReadOnlyBorrow", "OwnedTransfer", "SharedReference"]
lang: "zh-CN"
---
# FrameAccessMode

源码: [`FrameAccessMode.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Enums/FrameAccessMode.cs)

帧访问模式（中立枚举）。声明当前帧包装或出口句柄的访问权与释放责任。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public enum FrameAccessMode
```

## 备注

`ReadOnlyBorrow`：提供方（管线/源）释放，不可跨线程或跨调用持有，回调返回或下一次写入后失效——只读消费回调的入参。

`OwnedTransfer`：当前持有者释放，单所有者内可跨调用持有，Dispose 后失效——管线主干帧与导入源的寿命钉扎。

`SharedReference`：各持有者各还一份引用，可跨线程持有，最后一份 Release 后底层资源才释放——Clone 产物、Retain 钉扎中的帧、带寿命钉扎的出口描述符。

ReadOnlyBorrow 不获得延寿权；延长寿命必须走显式 Retain/Clone 通道。

**AccessMode 描述所有权/寿命状态，而非某次回调的临时访问权。**帧包装的取值反映它当前被谁持有：
管线主干帧为 `OwnedTransfer`，被 Retain/Clone 后为 `SharedReference`。
同一帧对象会多播给多个订阅方，无法逐订阅方编码访问权；因此 Sink 回调收到的帧一律按只读借用契约对待
（不得 Dispose、不得跨回调持有），该义务由 `IFrameSink`/`IHeadlessFrameConsumer` 契约规定，与 AccessMode 取值无关。
`ReadOnlyBorrow` 作为取值用于「句柄归生产者、消费方仅借用」的出口描述符等场景。
需要独立持有的消费方应 TryClone 取得自己的共享包装，而非改写被多播共享的原帧。

## 枚举值

| 值 | 说明 |
| --- | --- |
| `ReadOnlyBorrow` | 只读借用：仅可读、可同步拷贝，不得释放、不得跨调用持有； 提供方在回调返回或下一次写入后收回资源。 |
| `OwnedTransfer` | 所有权转移：当前持有者是唯一所有者，用完必须释放； 释放级联到底层资源（无其他引用时）。 |
| `SharedReference` | 共享引用：底层资源由引用计数钉扎，当前持有者持其中一份； 用完释放自己那一份，最后一份释放后底层资源才真正释放。 |
