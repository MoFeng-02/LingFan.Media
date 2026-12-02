---
title: "IFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IFrameResource", "Width", "Height", "Format", "TryCopy", "false"]
lang: "zh-CN"
---
# IFrameResource

源码: [`IFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IFrameResource.cs)

帧资源接口。统一 CPU 内存帧和 GPU 纹理帧的资源管理。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IFrameResource : IDisposable
```

## 备注

已知实现：

- `SoftwareFrameResource`（CPU 内存帧，纯托管实现，位于本契约层）
- GPU 纹理帧由各渲染/后端模块实现，例如 VulkanImageResource、MetalTextureResource（分属对应渲染工程）
- 平台特定原生帧（如 Android 的 AHardwareBuffer、Apple 的 CVPixelBuffer/IOSurface）由对应平台模块实现，不在此契约层

Renderer 侧用 pattern matching 匹配类型，AOT 安全。

## 成员

### Width

```csharp
int Width { get; }
```

帧宽度（像素）。

### Height

```csharp
int Height { get; }
```

帧高度（像素）。

### Format

```csharp
PixelFormat Format { get; }
```

像素格式。

### TryCopy

```csharp
bool TryCopy(out IFrameResource? copy);
```

尝试深拷贝媒体数据到新资源（与原资源零引用耦合）。默认返回 false 表示不支持。

实现要求：GPU 资源实现应优先做同 GPU API 的设备侧拷贝（blit 到新资源，
实现自持设备上下文）；设备侧拷贝不可用时回退 CPU 回读，产物为 CPU 资源，
像素格式变化以产物资源的 Format 如实自报。回退慢是可接受代价，
但不得在设备侧拷贝可用时绕过 GPU 路径。

CPU 资源实现做内存拷贝，保留像素格式、行步幅与布局。

产物所有权归调用方（OwnedTransfer），用完释放。同步操作，无 I/O。
