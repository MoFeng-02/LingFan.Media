---
title: "GpuTextureReadback"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/GpuTextureReadback.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["GpuTextureReadback", "Width", "Height", "Format", "Data", "Stride", "Dispose"]
lang: "zh-CN"
---
# GpuTextureReadback

源码: [`GpuTextureReadback.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/GpuTextureReadback.cs)

GPU 纹理 CPU 回读结果（中立、零外部引用）。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public sealed class GpuTextureReadback : IDisposable
```

## 备注

由 `ReadbackToCpu` 返回，承载紧凑像素快照。具体格式由 `Format` 标识；BGRA32 的 stride 为宽 x 4，NV12/P010 的 stride 为 Y 平面每行字节数。

**生命周期**：回读数据为托管 `byte`[] 快照，与原生 GPU 纹理解耦，调用方以 `using` 释放即可。本类型不持有原生句柄，避免与 GPU 帧资源双重释放——帧所有权始终由 VideoPipeline 的 ReturnFrame 闭环。

**池化支持**：生产者可经池化构造传入 `ArrayPool{T}` 租借数组，`Dispose` 时自动归还，消除每帧回读的大数组分配（1080p 每帧约 8MB，直接分配会落到 LOH）。`ArrayPool{T}` 为 BCL 中立类型，契约层零外部引用约束不受影响。消费方必须在 `using` 作用域内完成对 `Data` 的读取（归还后数据失效）。

## 成员

### Width

```csharp
public int Width { get; }
```

帧宽度（像素）。

### Height

```csharp
public int Height { get; }
```

帧高度（像素）。

### Format

```csharp
public PixelFormat Format { get; }
```

回读像素格式。

### Data

```csharp
public Memory<byte> Data { get; }
```

紧凑像素数据；NV12/P010 的色度平面紧跟 Y 平面。

### Stride

```csharp
public int Stride { get; }
```

Y 平面或主平面的每行字节数。

### 构造函数

```csharp
public GpuTextureReadback(int width, int height, PixelFormat format, byte[] data, int stride);
```

初始化回读结果。

**参数**

- `width`：宽度。
- `height`：高度。
- `format`：回读像素格式。
- `data`：像素数据（管理型 byte[]）。
- `stride`：主平面每行字节数。

### 构造函数

```csharp
public GpuTextureReadback(int width, int height, PixelFormat format, byte[] pooledData, int stride, int dataLength);
```

池化构造——包装 `ArrayPool{T}` 租借数组（租借数组通常长于所需，经 `dataLength` 截取有效区间），`Dispose` 时自动归还池。

**参数**

- `width`：宽度。
- `height`：高度。
- `format`：回读像素格式。
- `pooledData`：自 &lt;see cref="System.Buffers.ArrayPool{T}"/&gt; 租借的数组（本实例接管归还责任）。
- `stride`：主平面每行字节数。
- `dataLength`：有效数据长度（字节）。

### Dispose

```csharp
public void Dispose();
```

继承自基契约的文档。
