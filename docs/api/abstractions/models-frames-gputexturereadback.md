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

由 `ReadbackToCpu` 返回，承载紧凑 BGRA32 像素数据（stride = 宽 x 4，无行内填充），供 SkiaVideoPresenter 直接写入 WriteableBitmap。

**生命周期**：回读数据为托管 `byte`[] 快照，与原生 GPU 纹理解耦，调用方以 `using` 释放即可。本类型不持有原生句柄，避免与 GPU 帧资源双重释放——帧所有权始终由 VideoPipeline 的 ReturnFrame 闭环。

**池化支持**：生产者可经池化构造传入 `ArrayPool{T}` 租借数组，`Dispose` 时自动归还，消除每帧回读的大数组分配（1080p 每帧约 8MB，直接分配会落到 LOH）。`ArrayPool{T}` 为 BCL 中立类型，契约层零外部引用约束不受影响。消费方必须在 `using` 作用域内完成对 `Data` 的读取（归还后数据失效）。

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

Readback pixel format (always BGRA32).

### Data

```csharp
public Memory<byte> Data { get; }
```

BGRA32 pixel data (compact, stride = Width x 4).

### Stride

```csharp
public int Stride { get; }
```

Bytes per line (= Width x 4).

### Constructor

```csharp
public GpuTextureReadback(int width, int height, PixelFormat format, byte[] data, int stride);
```

Initialize the readback result.

**Parameters**

- `width`: Width.
- `height`: Height.
- `format`: Read back format (should be BGRA32).
- `data`: BGRA32 pixel data (managed byte[]).
- `stride`: Bytes per line.

### Constructor

```csharp
public GpuTextureReadback(int width, int height, PixelFormat format, byte[] pooledData, int stride, int dataLength);
```

池化构造——包装 `ArrayPool{T}` 租借数组（租借数组通常长于所需，经 `dataLength` 截取有效区间），`Dispose` 时自动归还池。

**Parameters**

- `width`: Width.
- `height`: Height.
- `format`: Read back format (should be BGRA32).
- `pooledData`: Leased arrays from &lt;see cref="System.Buffers.ArrayPool{T}"/&gt; (this instance assumes responsibility for return).
- `stride`: Bytes per line.
- `dataLength`: Effective data length (bytes).

### Dispose

```csharp
public void Dispose();
```

Inherits documentation from its base contract.
