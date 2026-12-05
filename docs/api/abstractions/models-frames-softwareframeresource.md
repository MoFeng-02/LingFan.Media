---
title: "SoftwareFrameResource"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/SoftwareFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["SoftwareFrameResource", "Width", "Height", "Format", "Data", "ColorInfo", "Stride", "TryRetain", "Release", "SetLastReleaseCallback", "TryCopy", "Dispose"]
lang: "en-US"
---
# SoftwareFrameResource

Source: [`SoftwareFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/SoftwareFrameResource.cs)

CPU memory frame resources. Implement `IFrameResource`.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public sealed class SoftwareFrameResource : IFrameResource, IShareableFrameResource
```

## Remarks

**为什么放在 Abstractions**：Backends.FFmpeg 只引用 Abstractions，而其 FFmpegVideoDecoder 在软件解码路径中必须创建 SoftwareFrameResource；放到 Renderers 模块会让 Backends 无法访问。

**内存所有权**：`Data` 表示资源拥有该内存。FFmpeg 软解拷贝路径先由 av_frame_get_buffer 分配、拷贝进 `Memory{T}`，再 av_frame_free 释放原生帧；常规路径从 ArrayPool 租借/归还以减少 GC 压力（60fps 下每秒约 60 帧）；零拷贝路径下 `Data` 直接映射原生引用计数 buffer，生命周期由中立 `IDisposable` 所有者控制，本层不依赖任何后端类型。

`Dispose` 归还 ArrayPool buffer 或释放零拷贝所有者（原生引用计数减一）。

**AOT 兼容**：sealed 类，无反射，ArrayPool 为运行时内置 API。

## Members

### Read

```csharp
public int RefCount => System.Threading.Volatile.Read(ref _refCount);
```

Current reference count (1=Creator only; &gt;1 = Shared references exist; 0 = released).

### Width

```csharp
public int Width { get; }
```

Inherits documentation from its base contract.

### Height

```csharp
public int Height { get; }
```

Inherits documentation from its base contract.

### Format

```csharp
public PixelFormat Format { get; }
```

Inherits documentation from its base contract.

### Data

```csharp
public Memory<byte> Data { get; }
```

CPU memory data (ownership, provided at the base by ArrayPool, external or native reference count buffers).

### ColorInfo

```csharp
public VideoColorInfo? ColorInfo { get; set; }
```

Frame color space description (can be empty; Passed through by the decoder, the rendering side selects YUV-&gt;RGB matrix, default when null).

### Stride

```csharp
public int Stride { get; internal set; }
```

平面 0 的行字节数（stride）。`0` 表示未指定——数据为紧凑布局（宽度 x 每像素字节数）；零拷贝路径传入原生 buffer 的实际 stride，可能因对齐填充大于紧凑行宽，渲染方须按行拷贝。

### Read

```csharp
public bool IsDisposed => System.Threading.Volatile.Read(ref _refCount) <= 0;
```

Inherits documentation from its base contract.

### Constructor

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format, int dataLength);
```

Create instances from `ArrayPool{T}` Leased memory to reduce GC pressure.

调用方通过 `Data`.`Span` 写入数据；Dispose 时自动归还数组到 `ArrayPool{T}`。

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `dataLength`: Required data length (in bytes). The actual leased array may be longer, but &lt;see cref="Data"/&gt; only contains the first &lt;paramref name="dataLength"/&gt; bytes.

### Constructor

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format, Memory<byte> data);
```

使用外部提供的 `Memory{T}` 创建实例（不租借 ArrayPool）。

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `data`: Externally provided data (owned by the caller, not released when Disposed).

### Constructor

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format,
    Memory<byte> data, int stride, IDisposable dataOwner);
```

零拷贝构造：`data` 直接映射原生引用计数 buffer，生命周期由 `dataOwner` 控制。

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `data`: Data view mapped to native memory (without copying).
- `stride`: Number of row bytes on plane 0 (native buffer actual stride, may include alignment padding).
- `dataOwner`: 原生内存所有者（中立 &lt;see cref="IDisposable"/&gt;，后端传入引用计数句柄）。Dispose 时释放该所有者，原生引用计数减一；所有者释放后不得再访问 &lt;see cref="Data"/&gt;。

### TryRetain

```csharp
public bool TryRetain();
```

Add a shared reference (atom). Released returns false.

### Release

```csharp
public bool Release();
```

Release a reference (atom). Releasing underlying memory upon zeroing and triggering the final release of the continuation.

### SetLastReleaseCallback

```csharp
public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;
```

Set the continuation when the last reference is zeroed (frame pool overlap, hang re-recovery, and wiring wiring; Called after zeroing and releasing the underlying layer).

### TryCopy

```csharp
public bool TryCopy(out IFrameResource? copy);
```

CPU memcpy copy (preserve format/stride/layout), resulting in independently owned new resources.

### Dispose

```csharp
public void Dispose() => Release();
```

Release the creator's reference (equivalent to `Release`; Only after resetting to zero does the underlying layer be released).
