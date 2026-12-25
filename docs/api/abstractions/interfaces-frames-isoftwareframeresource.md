---
title: "ISoftwareFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/ISoftwareFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ISoftwareFrameResource", "ReadOnlyData", "ColorInfo", "Stride"]
lang: "en-US"
---
# ISoftwareFrameResource

Source: [`ISoftwareFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/ISoftwareFrameResource.cs)

Read-only CPU video frame resources, providing borrowed views of pixels, colors, and flat layouts.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface ISoftwareFrameResource : IFrameResource
```

## Remarks

Implementations can own resources or use read-only borrowing during frame callbacks; The latter does not hold source resource references and cannot be saved across callbacks.

## Members

### ReadOnlyData

```csharp
ReadOnlyMemory<byte> ReadOnlyData { get; }
```

CPU pixel data, and the caller must not modify borrowed frames through the original array alias.

### ColorInfo

```csharp
VideoColorInfo? ColorInfo { get; }
```

Color space description.

### Stride

```csharp
int Stride { get; }
```

Number of rows and bytes on plane 0; 0 indicates a compact layout.
