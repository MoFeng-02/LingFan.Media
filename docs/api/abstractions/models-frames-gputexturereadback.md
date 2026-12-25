---
title: "GpuTextureReadback"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/GpuTextureReadback.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["GpuTextureReadback", "Width", "Height", "Format", "Data", "Stride", "Dispose"]
lang: "en-US"
---
# GpuTextureReadback

Source: [`GpuTextureReadback.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/GpuTextureReadback.cs)

GPU texture CPU readback results (neutral, zero external references).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public sealed class GpuTextureReadback : IDisposable
```

## Remarks

Returned from `ReadbackToCpu`, carrying compact pixel snapshots. The specific format is marked by `Format`; The stride for BGRA32 is width x 4, and for NV12/P010, stride is the number of bytes per line in the Y-plane.

**Lifecycle**: Readback data is a managed `byte`[] snapshot, decoupled from native GPU texture, and the caller releases it with `using`. This type does not hold native handles, avoiding dual release with GPU frame resources—frame ownership is always closed in the ReturnFrame loop of VideoPipeline.

**Pooling Support**: Producers can pass in `ArrayPool{T}` leased arrays via pooling constructs, and automatically return them when `Dispose` is used, eliminating large array allocations with per-frame readback (1080p is about 8MB per frame; direct allocation will result in LOH). `ArrayPool{T}` is a BCL-neutral type, and the contract layer has zero external reference constraints that are unaffected. The consumer must complete the read of `Data` within the scope of `using` (data becomes invalid upon return).

## Members

### Width

```csharp
public int Width { get; }
```

Frame width (pixels).

### Height

```csharp
public int Height { get; }
```

Frame height (pixels).

### Format

```csharp
public PixelFormat Format { get; }
```

Return pixel format.

### Data

```csharp
public Memory<byte> Data { get; }
```

Compact pixel data; The NV12/P010 chromaticity plane follows the Y plane.

### Stride

```csharp
public int Stride { get; }
```

The number of bytes per line in the Y-plane or master plane.

### Constructor

```csharp
public GpuTextureReadback(int width, int height, PixelFormat format, byte[] data, int stride);
```

Initialize the readback result.

**Parameters**

- `width`: Width.
- `height`: Height.
- `format`: Return pixel format.
- `data`: Pixel data (managed byte[]).
- `stride`: Number of bytes per line on the main plane.

### Constructor

```csharp
public GpuTextureReadback(int width, int height, PixelFormat format, byte[] pooledData, int stride, int dataLength);
```

Pooling Construction—wrap `ArrayPool{T}` leased arrays (leased arrays are usually longer than needed, and are intercepted by `dataLength` for valid intervals), and automatically return to the pool at `Dispose`.

**Parameters**

- `width`: Width.
- `height`: Height.
- `format`: Return pixel format.
- `pooledData`: Leased arrays from &lt;see cref="System.Buffers.ArrayPool{T}"/&gt; (this instance assumes responsibility for return).
- `stride`: Number of bytes per line on the main plane.
- `dataLength`: Effective data length (bytes).

### Dispose

```csharp
public void Dispose();
```

Inherits documentation from its base contract.
