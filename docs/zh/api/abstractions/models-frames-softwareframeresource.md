---
title: "SoftwareFrameResource"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/SoftwareFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["SoftwareFrameResource", "Width", "Height", "Format", "Data", "ColorInfo", "Stride", "SetColorInfo", "TryRetain", "Release", "SetLastReleaseCallback", "TryCopy", "Dispose"]
lang: "zh-CN"
---
# SoftwareFrameResource

源码: [`SoftwareFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/SoftwareFrameResource.cs)

CPU 内存帧资源。实现 `IFrameResource`。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public sealed class SoftwareFrameResource : ISoftwareFrameResource, IShareableFrameResource
```

## 备注

**为什么放在 Abstractions**：Backends.FFmpeg 只引用 Abstractions，而其 FFmpegVideoDecoder 在软件解码路径中必须创建 SoftwareFrameResource；放到 Renderers 模块会让 Backends 无法访问。

**内存所有权**：`Data` 表示资源拥有该内存。FFmpeg 软解拷贝路径先由 av_frame_get_buffer 分配、拷贝进 `Memory{T}`，再 av_frame_free 释放原生帧；常规路径从 ArrayPool 租借/归还以减少 GC 压力（60fps 下每秒约 60 帧）；零拷贝路径下 `Data` 直接映射原生引用计数 buffer，生命周期由中立 `IDisposable` 所有者控制，本层不依赖任何后端类型。

`Dispose` 归还 ArrayPool buffer 或释放零拷贝所有者（原生引用计数减一）。

**AOT 兼容**：sealed 类，无反射，ArrayPool 为运行时内置 API。

## 成员

### Read

```csharp
public int RefCount => System.Threading.Volatile.Read(ref _refCount);
```

当前引用计数（1=仅创建者；&gt;1=存在共享引用；0=已释放）。

### Width

```csharp
public int Width { get; }
```

继承自基契约的文档。

### Height

```csharp
public int Height { get; }
```

继承自基契约的文档。

### Format

```csharp
public PixelFormat Format { get; }
```

继承自基契约的文档。

### Data

```csharp
public Memory<byte> Data { get; }
```

CPU 内存数据（拥有所有权，底层由 ArrayPool、外部或原生引用计数 buffer 提供）。

### Data

```csharp
public ReadOnlyMemory<byte> ReadOnlyData => Data;
```

CPU 内存数据的只读视图。借用回调应通过此属性读取像素。

读取请始终使用本属性；生产端与独立副本可经 `Data` 写入。

### ColorInfo

```csharp
public VideoColorInfo? ColorInfo { get; internal set; }
```

帧的色彩空间描述（可空；由解码器透传，渲染端据此选 YUV-&gt;RGB 矩阵，null 时用默认）。

### Stride

```csharp
public int Stride { get; set; }
```

平面 0 的行字节数（stride）。`0` 表示未指定——数据为紧凑布局（宽度 x 每像素字节数）；零拷贝路径传入原生 buffer 的实际 stride，可能因对齐填充大于紧凑行宽，渲染方须按行拷贝。

### Read

```csharp
public bool IsDisposed => System.Threading.Volatile.Read(ref _refCount) <= 0;
```

继承自基契约的文档。

### 构造函数

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format, int dataLength);
```

从 `ArrayPool{T}` 租借内存创建实例，减少 GC 压力。

调用方通过 `Data`.`Span` 写入数据；Dispose 时自动归还数组到 `ArrayPool{T}`。

**参数**

- `width`：帧宽度（像素）。
- `height`：帧高度（像素）。
- `format`：像素格式。
- `dataLength`：所需数据长度（字节）。实际租借的数组可能更长，但 &lt;see cref="Data"/&gt; 仅包含前 &lt;paramref name="dataLength"/&gt; 字节。

### 构造函数

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format, Memory<byte> data);
```

使用外部提供的 `Memory{T}` 创建实例（不租借 ArrayPool）。

**参数**

- `width`：帧宽度（像素）。
- `height`：帧高度（像素）。
- `format`：像素格式。
- `data`：外部提供的数据（调用方拥有所有权，Dispose 时不释放）。

### SetColorInfo

```csharp
public void SetColorInfo(VideoColorInfo? colorInfo) => ColorInfo = colorInfo;
```

设置生产端色彩元数据，供解码器与独立副本写入；借用方经 `ColorInfo` 只读访问。

**参数**

- `colorInfo`：色彩空间描述。

### 构造函数

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format,
    Memory<byte> data, int stride, IDisposable dataOwner);
```

零拷贝构造：`data` 直接映射原生引用计数 buffer，生命周期由 `dataOwner` 控制。

**参数**

- `width`：帧宽度（像素）。
- `height`：帧高度（像素）。
- `format`：像素格式。
- `data`：映射原生内存的数据视图（不经拷贝）。
- `stride`：平面 0 的行字节数（原生 buffer 实际 stride，可能含对齐填充）。
- `dataOwner`：原生内存所有者（中立 &lt;see cref="IDisposable"/&gt;，后端传入引用计数句柄）。Dispose 时释放该所有者，原生引用计数减一；所有者释放后不得再访问 &lt;see cref="Data"/&gt;。

### TryRetain

```csharp
public bool TryRetain();
```

增加一份共享引用（原子）。已释放返回 false。

### Release

```csharp
public bool Release();
```

释放一份引用（原子）。归零时释放底层内存并触发最后释放续体。

### SetLastReleaseCallback

```csharp
public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;
```

设置最后引用归零时的续体（帧池交叠挂起重回收接线用；归零释放底层后调用）。

### TryCopy

```csharp
public bool TryCopy(out IFrameResource? copy);
```

CPU memcpy 拷贝（保留格式/Stride/布局），产物为独立拥有的新资源。

### Dispose

```csharp
public void Dispose() => Release();
```

释放创建者那份引用（等价 `Release`；归零才释放底层）。
