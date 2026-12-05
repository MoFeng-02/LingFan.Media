---
title: "struct"
type: "record"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoColorInfo.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["struct"]
lang: "en-US"
---
# struct

Source: [`VideoColorInfo.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoColorInfo.cs)

Color space description of the video frame (propagated by the decoder from the container/output format for rendering to select the correct YUV-&gt;RGB conversion).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public readonly record struct VideoColorInfo(ColorStandard Standard, ColorRange Range, ColorTransfer Transfer)
```

## Remarks

`Standard` 与 `Range` 决定
YUV-&gt;RGB 的亮度/色差矩阵与分量偏移；`Transfer` 标识传输特性。
前两者均未指定（`IsSpecified` 为 `false`）时，
渲染端回退 BT.601-Full。

## Members

### Unspecified

```csharp
public bool IsSpecified => Standard != ColorStandard.Unspecified || Range != ColorRange.Unspecified;
```

Whether at least one color parameter is specified—the rendering side determines whether to convert according to the specified matrix.
