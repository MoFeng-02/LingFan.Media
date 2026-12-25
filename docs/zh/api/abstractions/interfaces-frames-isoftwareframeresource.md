---
title: "ISoftwareFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/ISoftwareFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ISoftwareFrameResource", "ReadOnlyData", "ColorInfo", "Stride"]
lang: "zh-CN"
---
# ISoftwareFrameResource

源码: [`ISoftwareFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/ISoftwareFrameResource.cs)

只读 CPU 视频帧资源，提供像素、色彩和平面布局的借用视图。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface ISoftwareFrameResource : IFrameResource
```

## 备注

实现可以拥有资源，也可以是帧回调期间的只读借用；后者不持有源资源引用，不得跨回调保存。

## 成员

### ReadOnlyData

```csharp
ReadOnlyMemory<byte> ReadOnlyData { get; }
```

CPU 像素数据，调用方不得通过原数组别名修改借用帧。

### ColorInfo

```csharp
VideoColorInfo? ColorInfo { get; }
```

色彩空间描述。

### Stride

```csharp
int Stride { get; }
```

平面 0 的行字节数；0 表示紧凑布局。
