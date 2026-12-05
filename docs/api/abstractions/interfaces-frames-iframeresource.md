---
title: "IFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IFrameResource", "Width", "Height", "Format", "TryCopy", "false"]
lang: "en-US"
---
# IFrameResource

Source: [`IFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IFrameResource.cs)

Frame resource interface. Unified resource management of CPU memory frames and GPU texture frames.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IFrameResource : IDisposable
```

## Remarks

Known implementations:

- `SoftwareFrameResource` (CPU memory frames, purely managed implementation, located at this contract layer)
- GPU texture frames are implemented by various rendering/backend modules, such as VulkanImageResource and MetalTextureResource (corresponding to the rendering project)
- Platform-specific native frames (such as Android's AHardwareBuffer, Apple's CVPixelBuffer/IOSurface) are implemented by their respective platform modules and are not at this contract layer

The renderer side uses pattern matching to match types, ensuring AOT security.

## Members

### Width

```csharp
int Width { get; }
```

Frame width (pixels).

### Height

```csharp
int Height { get; }
```

Frame height (pixels).

### Format

```csharp
PixelFormat Format { get; }
```

Pixel format.

### TryCopy

```csharp
bool TryCopy(out IFrameResource? copy);
```

Attempt to deep-copy media data to a new resource (coupling zero reference to the original resource). Returns false by default to indicate unsupported.

实现要求：GPU 资源应优先做同 GPU API 的设备侧拷贝（blit 到新资源，实现自持设备上下文）；设备侧拷贝不可用时回退 CPU 回读，产物为 CPU 资源，像素格式变化以产物资源的 Format 如实自报。回退慢是可接受代价，但不得在设备侧拷贝可用时绕过 GPU 路径。

CPU 资源做内存拷贝，保留像素格式、行步幅与布局。

产物所有权归调用方（OwnedTransfer），用完释放。同步操作，无 I/O。
