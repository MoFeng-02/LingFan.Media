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

语义收敛：

- `ReadOnlyBorrow`：提供方（管线/源）释放；不可跨线程/跨调用持有；
回调返回或下一次写入后失效。对应只读消费回调入参。
- `OwnedTransfer`：当前持有者释放；单所有者内可跨调用持有；Dispose 失效。
对应管线主干帧与导入源寿命钉扎。
- `SharedReference`：各持有者各还一份引用；可跨线程持有；最后一份 Release 后底层资源才释放。
对应 Clone 产物、Retain 钉扎中的帧、带寿命钉扎的出口描述符。

既有只读借用契约语义不变：ReadOnlyBorrow 路径不因本枚举获得延寿权；
延长寿命必须走显式 Retain/Clone 通道。

## 枚举值

| 值 | 说明 |
| --- | --- |
| `ReadOnlyBorrow` | 只读借用：仅可读、可同步拷贝，不得释放、不得跨调用持有； 提供方在回调返回或下一次写入后收回资源。 |
| `OwnedTransfer` | 所有权转移：当前持有者是唯一所有者，用完必须释放； 释放级联到底层资源（无其他引用时）。 |
| `SharedReference` | 共享引用：底层资源由引用计数钉扎，当前持有者持其中一份； 用完释放自己那一份，最后一份释放后底层资源才真正释放。 |
