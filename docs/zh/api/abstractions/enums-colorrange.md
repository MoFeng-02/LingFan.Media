---
title: "ColorRange"
type: "enum"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Enums/ColorRange.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ColorRange", "Unspecified", "Full", "Limited"]
lang: "zh-CN"
---
# ColorRange

源码: [`ColorRange.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Enums/ColorRange.cs)

视频分量的取值区间（Full 或 Limited），决定 YUV-&gt;RGB 转换前是否需要偏移/缩放补偿。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public enum ColorRange : int
```

## 备注

Limited（TV 区间）：Y 在 16 到 235 区间、色差在 16 到 240 区间，转换前须做偏移与缩放补偿；
Full（PC 区间）：0..255 直接使用。各后端应将自身范围字段映射到本枚举；
未指定（`Unspecified`）时渲染端回退默认。

## 枚举值

| 值 | 说明 |
| --- | --- |
| `Unspecified` | 未指定。 |
| `Full` | Full range（0..255）。 |
| `Limited` | Limited range（TV 区间）。 |
