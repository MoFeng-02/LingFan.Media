---
title: "IGpuFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuFrameResource"]
lang: "zh-CN"
---
# IGpuFrameResource

源码: [`IGpuFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuFrameResource.cs)

设备侧视频帧承载标记，包括纹理和平台原生 GPU 缓冲。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IGpuFrameResource : IFrameResource
```

## 备注

仅表示帧不是 CPU 软件资源，不代表可直接用于任意 GPU API。
纹理访问使用 `IGpuTextureResource`；平台缓冲通过具体中立描述符导入。
