---
title: "IGpuFrameProducer"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuFrameProducer.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuFrameProducer", "ApiType", "TryImport", "IsImportSupported", "null"]
lang: "en-US"
---
# IGpuFrameProducer

Source: [`IGpuFrameProducer.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IGpuFrameProducer.cs)

Neutral GPU Frame Producer Bridge: implemented by the renderer assembly and registered as a Singleton, the decoding backend relies solely on this abstraction.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IGpuFrameProducer
```

## Remarks

解码器把其原生解码输出（D3D11 共享句柄 / Linux dma_buf / AHardwareBuffer / IOSurface）经本桥导入为当前渲染器 GPU-API 的纹理（`IGpuTextureResource`），实现零拷贝上屏。与 `IGpuDeviceContext` 同为 Abstractions 中立桥，严守依赖倒置——解码后端不反向引用渲染器程序集，亦不感知具体 GPU-API 绑定的创建细节（VkImage 创建由生产者完成）。

**能力自报 + 行为副作用双判据**：`TryImport` 在扩展不可用、原生句柄无效或导入失败时返回 `false`，调用方须回落软件解码并计入 CPU 拷贝统计。

**异步策略**：`TryImport` 为同步原生调用——GPU 纹理导入无 I/O await；实现保持同步，不补 async（补即伪异步）。

**多注册匹配口径**：同 ApiType 有多个生产者注册时，消费方取注册序首个匹配（注册顺序即优先级）。

## Members

### ApiType

```csharp
GPUApiType ApiType { get; }
```

GPU APIs targeted by this producer (must match the activated renderer and be matched by the decoder using `ApiType`).

### TryImport

```csharp
bool TryImport(GpuFrameImportSource source, out IGpuTextureResource? texture);
```

Try importing the native decoded output as a renderer's GPU-API texture (zero-copy).

fd 所有权（Linux dma_buf）：返回 `false` 时生产者必须关闭 source 携带的全部已开启 fd（以 PlaneFds 为准，含 Handle）；返回 `true` 时 fd 由导入方消费后关闭（单一责任人，不做双保险）。

**Parameters**

- `source`: Decode native output descriptions (handle / size / format / slice).
- `texture`: On success, the renderer's GPU-API texture (&lt;see cref="IGpuTextureResource"/&gt;) is granted, and the caller acquires ownership; On failure&lt;see langword="null"/&gt;.

**Returns**: `true`=zero-copy import successful; `false`=Not available, the caller returns to soft resolution.

### IsImportSupported

```csharp
bool IsImportSupported(GpuFrameImportKind kind) => false;
```

Preflight: Whether this producer supports importing native decoding outputs of specified types (the decoder decides whether to enable the corresponding zero-copy path accordingly).

**与 `TryImport` 的分工**：本方法是「路径启用前」的能力预检（如 Android 解码器在 configure 到 ImageReader Surface 前判定 AHB 导入可行性），避免在注定失败的路径上消耗解码器重建成本；`TryImport` 仍是运行时导入的行为判据。

默认实现保守返回 `false`：未显式声明支持即视为不支持，解码器据此不启用对应零拷贝路径。

**对生产者的要求**：支持某 `GpuFrameImportKind` 的生产者必须覆写本方法按实际能力返回 `true`；本预检须与 `TryImport` 的平台/类型门控一致，运行时仍由 TryImport 兜底。

**Parameters**

- `kind`: Decode native output types.

**Returns**: `true`=Supports importing this type (corresponding zero-copy path can be enabled).

### null

```csharp
byte[]? DecodeAdapterLuidHint => null;
```

解码设备对齐提示（可选）：生产者声明解码侧共享句柄应产自哪张 GPU，供解码器在创建自有解码设备前对齐适配器，使跨 API 导入落在同一 GPU 上。

**用途**：跨 GPU/跨厂商导入共享句柄会被驱动拒绝。多数渲染器可自由选卡（如 Vulkan 按 LUID 对齐到解码卡）；但有的渲染上下文被平台钉死在特定 GPU——典型是 Windows WGL：GL 上下文绑定窗口所在显示器的 GPU，渲染器无法搬走。此时对齐方向必须反转，解码设备向渲染上下文所在 GPU 靠拢，本属性即该反向对齐的中立通道。

**语义**：返回 8 字节适配器 LUID（小端，与 DXGI_ADAPTER_DESC1.LUID 一致）表示建议解码设备落在该适配器；返回 `null` 表示无对齐要求（解码器沿用自身选卡策略）。提示是**建议而非强制**：解码器须先验证目标适配器具备所需解码能力，不具备时忽略提示并按自身策略回落。

**异步策略**：同步属性（纯查询或轻量原生调用，无 I/O await）。默认实现返回 `null`。
