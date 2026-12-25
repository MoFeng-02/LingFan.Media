---
title: "IGpuTextureResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuTextureResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuTextureResource", "NativeTextureHandle", "SubresourceIndex", "ReadbackToCpu", "TryExport", "false"]
lang: "zh-CN"
---
# IGpuTextureResource

源码: [`IGpuTextureResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuTextureResource.cs)

中立 GPU 纹理帧资源契约（跨层共享，零外部引用）。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IGpuTextureResource : IGpuFrameResource
```

## 备注

由具体渲染器/后端实现（如 `LingFan.Media.Renderers.Vulkan.VulkanImageResource`），
供 Avalonia / Outputs 等层以平台无关方式消费 GPU 纹理（例如 CPU 回读后送入 Skia WriteableBitmap 回退路径），
而无需引用具体渲染器模块，严守依赖倒置。与 `IGpuDeviceContext` 同为 Abstractions 中立桥。

**异步策略**：`ReadbackToCpu` 为同步 COM/原生调用——D3D11/GL 纹理回读
无真实 I/O await。实现保持同步，不补 async（补即伪异步）。

## 成员

### NativeTextureHandle

```csharp
IntPtr NativeTextureHandle { get; }
```

原生 GPU 纹理句柄（如 ID3D11Texture2D* 的 COM 指针）。
供渲染器直接 GPU 拷贝（零拷贝路径），无需 CPU 回读。

调用方负责确保使用期间资源不被释放（如渲染器持锁或帧引用计数）。
句柄所有权归 `IFrameResource` 实现的 `Dispose` 管理。

### SubresourceIndex

```csharp
int SubresourceIndex { get; }
```

子资源索引（纹理数组切片索引，非数组时为 0）。
DXVA 硬解输出纹理数组时，需用此索引通过 CopySubresourceRegion 拷贝正确的切片。

### ReadbackToCpu

```csharp
GpuTextureReadback ReadbackToCpu();
```

将 GPU 纹理回读到 CPU，返回紧凑 BGRA32 像素数据（供 Avalonia Skia 回退路径直接写入 WriteableBitmap）。
实现负责创建暂存纹理、拷贝、Map 读取，并按源格式转换为 BGRA32。

**返回**：CPU 回读结果（中立 `GpuTextureReadback`，由调用方 Dispose）。

### Unknown

```csharp
GPUApiType ApiType => GPUApiType.Unknown;
```

本纹理所属 GPU API（实现自报）。默认 Unknown 表示未自报，
消费方应走保守路径（CPU 回读），不得猜测。

### TryExport

```csharp
bool TryExport(out FrameExportDescriptor descriptor);
```

尝试导出中立出口描述符，供任意下游（自有渲染管线、推理、合成）导入。
默认返回 false 表示本实现不支持导出，下游应改走深拷贝或 ReadbackToCpu。

成功时描述符内句柄与同步原语的存活期、释放责任按描述符字段语义表执行；
失败时实现必须在返回前释放已产生的一切原生句柄（含 LifetimeOwner）。
同步原生调用，无 I/O，保持同步。
