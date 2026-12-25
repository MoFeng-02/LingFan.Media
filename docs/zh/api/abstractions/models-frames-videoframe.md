---
title: "VideoFrame"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoFrame.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["VideoFrame", "Width", "Height", "Format", "Resource", "Timestamp", "Duration", "KeyFrame", "ColorInfo", "RotationDegrees", "IsDisposed", "AccessMode", "DataOwner", "TryRetain", "Release", "TryClone", "TryCopy", "Reset", "Dispose", "BorrowedVideoFrame"]
lang: "zh-CN"
---
# VideoFrame

源码: [`VideoFrame.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoFrame.cs)

视频帧。实现 `IDisposableFrame`，级联释放 `Resource`。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public class VideoFrame : IDisposableFrame
```

## 备注

帧所有权转移语义：Decoder -&gt; FrameQueue -&gt; Renderer。

Dispose 时必须级联释放 IFrameResource（GPU 纹理/CPU 内存），防止资源泄漏。

属性使用 internal set，`Reset` 方法供解码器复用帧实例（帧池化）。

## 成员

### Width

```csharp
public int Width { get; internal set; }
```

帧宽度（像素）。

### Height

```csharp
public int Height { get; internal set; }
```

帧高度（像素）。

### Format

```csharp
public PixelFormat Format { get; internal set; }
```

像素格式。

### Resource

```csharp
public IFrameResource? Resource { get; internal set; }
```

帧资源（`SoftwareFrameResource`=CPU 内存，或 GPU 纹理=零拷贝句柄）。

可为 null（池中未填充的空壳），`Reset` 填充实际资源。
消费方通过 pattern matching 访问，null 不会导致 NRE。

### Timestamp

```csharp
public TimeSpan Timestamp { get; internal set; }
```

显示时间戳（PTS）。由解码器和视频处理器在拥有帧时写入。

### Duration

```csharp
public TimeSpan Duration { get; internal set; }
```

帧持续时间。由解码器和视频处理器在拥有帧时写入。

### KeyFrame

```csharp
public bool KeyFrame { get; internal set; }
```

是否关键帧。

### ColorInfo

```csharp
public VideoColorInfo? ColorInfo { get; set; }
```

帧的色彩空间描述（可空；渲染端据此选 YUV-&gt;RGB 矩阵，null 时用默认矩阵，见 `VideoColorInfo`）。

### RotationDegrees

```csharp
public int RotationDegrees { get; internal set; }
```

显示旋转（度，0/90/180/270）。由容器元数据（如 MP4 tkhd 旋转矩阵）给出，
解码器输出像素本身不旋转——渲染端须按此角度旋转呈现（90/270 度 时显示宽高互换）。

### IsDisposed

```csharp
public bool IsDisposed { get; private set; }
```

继承自基契约的文档。

### AccessMode

```csharp
public FrameAccessMode AccessMode { get; internal set; } = FrameAccessMode.OwnedTransfer;
```

访问模式（默认 OwnedTransfer；TryRetain/TryClone 后置 SharedReference）。

### DataOwner

```csharp
public IDisposable? DataOwner { get; internal set; }
```

随帧一并释放的原生所有权（可空）。

零拷贝场景下用于钉住解码器切片等原生引用直到帧释放；与 `Resource` 一并级联释放。

### TryRetain

```csharp
public bool TryRetain();
```

增加一份资源引用（原子），并把本帧标记为共享引用。资源不可共享或已释放返回 false。

本方法就地改写当前帧包装的 `AccessMode`；该包装可能被多播共享，
改写对所有持有同一包装的订阅方可见。需要独立传递/释放的消费方应改用 `TryClone`。

### Release

```csharp
public bool Release();
```

释放一份资源引用。资源不可共享返回 false。

### TryClone

```csharp
public bool TryClone(out VideoFrame? clone);
```

克隆一帧共享同一资源（隐含一份引用）；产物不从池租借、元数据值拷贝。不可共享返回 false。

带外部原生钉扎（`DataOwner` 非 null，如 MF GPU-import 的 DXVA 切片保活）时返回 false：
钉扎非引用计数可共享，克隆无法继承其寿命，产出克隆会让克隆体活过钉扎、采样到被覆写的内存。
需要独立副本时用 `TryCopy`（深拷贝不依赖钉扎）；就地共享用 `TryRetain`（同一包装仍持钉扎）。

### TryCopy

```csharp
public bool TryCopy(out VideoFrame? copy);
```

拷贝一帧（委托资源层 TryCopy，零分支）；产物独立拥有。资源不支持拷贝返回 false。

资源层允许回读副本改变像素格式（如 GPU 帧回读为 BGRA32 CPU 副本），产物帧外壳的
宽高与像素格式随产物资源如实自报，不沿用原帧的 GPU 格式，保证外壳与资源一致。

### 构造函数

```csharp
public VideoFrame(int width, int height, PixelFormat format, IFrameResource resource,
    TimeSpan timestamp, TimeSpan duration, bool keyFrame, VideoColorInfo? colorInfo = null,
    int rotationDegrees = 0, IDisposable? dataOwner = null);
```

初始化 `VideoFrame` 的新实例。

**参数**

- `width`：帧宽度（像素）。
- `height`：帧高度（像素）。
- `format`：像素格式。
- `resource`：帧资源（CPU 内存或 GPU 纹理）。
- `timestamp`：显示时间戳（PTS）。
- `duration`：帧持续时间。
- `keyFrame`：是否关键帧。
- `colorInfo`：色彩空间描述（可空）。
- `rotationDegrees`：显示旋转角度（0/90/180/270）。
- `dataOwner`：随帧释放的原生所有权（可空）。

### 构造函数

```csharp
public VideoFrame();
```

无参构造函数（供 FramePool 工厂创建空壳）。

仅供帧对象池使用。调用方须通过 `Reset` 填充实际数据。

### Reset

```csharp
public void Reset(int width, int height, PixelFormat format, IFrameResource? resource,
    TimeSpan timestamp, TimeSpan duration, bool keyFrame, VideoColorInfo? colorInfo = null,
    int rotationDegrees = 0, IDisposable? dataOwner = null);
```

重置帧状态，供 FramePool 复用。
释放旧 Resource，设置新属性值，重置 IsDisposed。

**参数**

- `width`：帧宽度。
- `height`：帧高度。
- `format`：像素格式。
- `resource`：帧资源。
- `timestamp`：显示时间戳。
- `duration`：帧持续时间。
- `keyFrame`：是否关键帧。
- `colorInfo`：色彩空间描述（可空）。
- `rotationDegrees`：显示旋转角度（0/90/180/270）。
- `dataOwner`：随帧释放的原生所有权（可空）。

### Dispose

```csharp
public virtual void Dispose();
    public BorrowedVideoFrame(VideoFrame source) : base(source);
    public override void Dispose();
```

释放帧资源，级联释放 `Resource`。
