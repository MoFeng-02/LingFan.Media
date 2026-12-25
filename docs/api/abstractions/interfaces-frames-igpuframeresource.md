---
title: "IGpuFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuFrameResource"]
lang: "en-US"
---
# IGpuFrameResource

Source: [`IGpuFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuFrameResource.cs)

Device-side video frame bearer marks, including textures and platform-native GPU buffers.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IGpuFrameResource : IFrameResource
```

## Remarks

It only means that frames are not CPU software resources, but it does not mean they can be directly used for any GPU API.
Texture access uses `IGpuTextureResource`; Platform buffers are imported through specific neutral descriptors.
