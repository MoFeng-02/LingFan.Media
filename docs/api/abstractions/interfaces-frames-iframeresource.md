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

Implementation requirements: GPU resources should prioritize device-side copies of the same GPU API (blit to new resources, enabling self-owned device context); When device-side copy is unavailable, it rolls back CPU readback, producing CPU resources. Pixel format changes are self-reported truthfully according to the product's resource format. Slow rollback is an acceptable trade-off, but you must not bypass the GPU path when device-side copies are available.

CPU resources are made to memory copying, preserving pixel format, line stride, and layout.

Ownership of the product belongs to the caller (OwnedTransfer) and is released after use. Synchronous operation with no I/O.
