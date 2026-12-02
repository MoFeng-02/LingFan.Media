---
title: "struct"
type: "record"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/FrameExportDescriptor.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["struct", "MemorySize", "MemoryOffset", "NativeImage", "NativeDeviceMemory", "NativeImageLayout", "NativeVkFormat", "NativeQueueFamilyIndex", "NativeImageUsage", "NativeImageTiling", "SubresourceIndex", "ArrayLayers", "DrmModifier", "DrmFourcc", "PlaneCount", "PlaneFds", "PlaneOffsets", "PlanePitches", "0"]
lang: "zh-CN"
---
# struct

源码: [`FrameExportDescriptor.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/FrameExportDescriptor.cs)

中立帧出口描述符（纯数据值对象）。描述一块可被任意下游（自有渲染管线、推理、合成）导入的帧资源。
泛化共享表面描述符蓝本：保留源格式与色彩快照（不做 RGBA 收敛），可携带寿命钉扎与逐平面布局。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public readonly record struct FrameExportDescriptor(
    nint Handle,
    SharedGpuHandleKind Kind,
    int Width,
    int Height,
    ulong Version,
    PixelFormat Format,
    VideoColorInfo? ColorInfo,
    int RotationDegrees,
    FrameAccessMode AccessMode,
    IDisposable? LifetimeOwner,
    SharedGpuSyncMode SyncMode,
    SharedGpuSemaphorePair? Semaphores,
    ulong ConsumerAcquireKey,
    ulong ConsumerReleaseKey)
```

## 备注

**字段语义表（按 Kind 分派，唯一约定）**：继承共享表面描述符的表，新增 LinuxDmaBufFd 行——
Handle=主 fd、PlaneFds/PlaneOffsets/PlanePitches 必填、DrmModifier/DrmFourcc 必填、MemorySize 按导入路径需要。
表外原生字段保持 0；同一字段不得承载两种含义，消费方必须先看 Kind 再解引用。

**句柄存活期**：AccessMode=ReadOnlyBorrow 时句柄归生产者，有效期至下一次导出或生产者释放，
跨调用持有须自行 dup / CFRetain 并担责；AccessMode=SharedReference 时描述符携带 LifetimeOwner，
下游用完 Dispose 它即还一份引用。

**LifetimeOwner 转移语义**（与导入源同口径）：交出后调用方不得再释放；
接收方消费失败必须在返回前 Dispose，成功则挂接到自身资源寿命。

**出口=导入对称**：本描述符字段与 GpuFrameImportSource 一一对应，下游可一次映射为导入源喂给自有管线；
契约层不提供转换方法（零实现），映射由消费侧一次分派完成。

**同步访问协议（四步，每次访问动态执行）**：
1 acquire——Semaphores 模型 wait ConsumerWaitHandle，KeyedMutex 模型以 ConsumerAcquireKey 取锁，None 模型须平台明确保证顺序；
2 use——采样/拷贝/推理；
3 signal——Semaphores 模型 signal ConsumerSignalHandle，KeyedMutex 模型以 ConsumerReleaseKey 交还（只 acquire 不 signal 会让生产者永久阻塞）；
4 release——释放自己那份引用（SharedReference）或按借用约定归还。

**引用计数与同步正交**：资源活着不等于 GPU 已写完；计数管 CPU 侧寿命，每次访问仍须走本协议。
同步状态不固化进帧对象——描述符携带的是原语句柄（静态），wait/signal 是每次访问的动态动作。

**与共享表面描述符的分工**：后者继续服务宿主 UI 合成器路径（RGBA 收敛、源持有句柄）；
本类型面向任意下游（保留源格式与色彩、可携带寿命钉扎）。两型并存，后端按消费场景择一填充。

**AOT 兼容**：readonly record struct，无反射、无装箱路径。

## 成员

### MemorySize

```csharp
public ulong MemorySize { get; init; }
```

承载本帧的外部内存分配字节数（按导入路径需要填写）。

### MemoryOffset

```csharp
public ulong MemoryOffset { get; init; }
```

本帧在外部内存中的字节偏移。

### NativeImage

```csharp
public nint NativeImage { get; init; }
```

原生图像句柄（含义由 Kind 唯一决定）。

### NativeDeviceMemory

```csharp
public nint NativeDeviceMemory { get; init; }
```

原生 VkDeviceMemory 句柄（仅相应 Kind 有效）。

### NativeImageLayout

```csharp
public uint NativeImageLayout { get; init; }
```

图像实际布局（VkImageLayout 数值，须与真实布局一致）。

### NativeVkFormat

```csharp
public uint NativeVkFormat { get; init; }
```

图像 VkFormat 数值。

### NativeQueueFamilyIndex

```csharp
public uint NativeQueueFamilyIndex { get; init; }
```

图像当前所属队列族索引。

### NativeImageUsage

```csharp
public uint NativeImageUsage { get; init; }
```

图像 VkImageUsageFlags 数值。

### NativeImageTiling

```csharp
public uint NativeImageTiling { get; init; }
```

图像 VkImageTiling 数值。

### SubresourceIndex

```csharp
public int SubresourceIndex { get; init; }
```

子资源索引（纹理数组切片，非数组为 0）。

### ArrayLayers

```csharp
public int ArrayLayers { get; init; }
```

数组层数（缺省 1）。

### DrmModifier

```csharp
public ulong DrmModifier { get; init; }
```

DRM 格式修饰符（LinuxDmaBufFd 必填）。

### DrmFourcc

```csharp
public int DrmFourcc { get; init; }
```

DRM fourcc（LinuxDmaBufFd 必填）。

### PlaneCount

```csharp
public int PlaneCount { get; init; }
```

平面数（CPU 多平面与 dma_buf 共用）。

### PlaneFds

```csharp
public int[]? PlaneFds { get; init; }
```

逐平面 fd（LinuxDmaBufFd 必填；失败出口须关闭全部已开启 fd）。

### PlaneOffsets

```csharp
public uint[]? PlaneOffsets { get; init; }
```

逐平面字节偏移。

### PlanePitches

```csharp
public uint[]? PlanePitches { get; init; }
```

逐平面行步幅。

### 0

```csharp
public bool IsValid => Handle != nint.Zero && Width > 0 && Height > 0;
```

句柄是否有效（非空且尺寸为正）；按 Kind 的完整必填判据见字段语义表。
