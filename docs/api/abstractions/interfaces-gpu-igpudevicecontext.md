---
title: "IGpuDeviceContext"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Gpu/IGpuDeviceContext.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IGpuDeviceContext", "ApiType", "DeviceHandle", "ContextHandle", "SharedDevice", "SharedPhysicalDevice", "VideoQueueFamilyIndex", "GraphicsQueueFamilyIndex", "false", "IsInitialized", "InitializeAsync", "GetCapabilities"]
lang: "en-US"
---
# IGpuDeviceContext

Source: [`IGpuDeviceContext.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Gpu/IGpuDeviceContext.cs)

Neutral GPU device context contract (cross-layer sharing, zero external references).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IGpuDeviceContext
```

## Remarks

作为 Abstractions 中立桥，供 Avalonia / Outputs 等层查询 GPU 能力或获取纹理句柄，
而无需引用具体渲染器模块（如 Renderers.D3D11），严守依赖倒置。

**异步策略**：`InitializeAsync` 为接口契约——当底层共享 GPU 设备已由
工厂（如 `D3D11RendererFactory`）创建、本方法仅做能力查询（同步 COM 调用）**无真实 I/O await** 时，
实现返回 `CompletedTask`（非伪异步，因无隐藏阻塞）。若某后端实现中确需异步初始化，
则一路 `await` 实现真异步。判断口诀：方法体有无真实 await -&gt; 有则走 async，无则返回 Task.CompletedTask。

## Members

### ApiType

```csharp
GPUApiType ApiType { get; }
```

GPU API type.

### DeviceHandle

```csharp
IntPtr DeviceHandle { get; }
```

Share native GPU device handles (such as pointers to ID3D11Device*). When no device is present, it is `Zero`.

**Pointer semantics determined by `ApiType`**: This property only commits to `ContextHandle`
"The integer form of the native handle" does not promise which object it points to—the consumer must first assign and then decrypt according to `ApiType`,
Do not hard-crack according to the shape of a single backend.

### ContextHandle

```csharp
IntPtr ContextHandle { get; }
```

Share the GPU device context native handle (such as the ID3D11DeviceContext* pointer).
Used for hardware decoder initialization (D3D11VA requires device + device_context). When there is no context, it is `Zero`.

**Pointer semantics are determined by `ApiType`**:D 3D11 is the device context; Under the OpenGL family backend
The actual host is `EGLDisplay` (GL does not have an independent object corresponding to the device context). The consumer must comply with the requirements
`ApiType` Used after assignment; do not apply the same explanation across backends.

### SharedDevice

```csharp
object? SharedDevice { get; }
```

Shared GPU device objects (runtime explicit cast, such as ID3D11Device / Device (Vulkan)).
Allows decoder multiplexing renderer shared devices for zero copying; When no device is present, it is `null`.

### SharedPhysicalDevice

```csharp
object? SharedPhysicalDevice { get; }
```

Shared GPU physical device objects (provided when Vulkan and others require zero copies of "Physical Device alignment," boxed PhysicalDevice).
Non-Vulkan backends are set to `null`.

### VideoQueueFamilyIndex

```csharp
uint VideoQueueFamilyIndex { get; }
```

Video decoding queue family index (corresponding to `VK_QUEUE_VIDEO_DECODE_BIT_KHR`).
The video-decode extension is enabled when the device is created and the queue family exists for it to be `MaxValue`; Otherwise, it is `MaxValue` (decoder drops software to decode).

### GraphicsQueueFamilyIndex

```csharp
uint GraphicsQueueFamilyIndex { get; }
```

Graphics rendering queue family index (corresponding to `VK_QUEUE_GRAPHICS_BIT`).
Vulkan hard-coded DPB images must be shared between the "video-decode queue family" and the "graphic queue family" (cross-queue family zero-copy read/write upload).
This value is used by the decoder to correctly set the queue family list for `VK_SHARING_MODE_CONCURRENT` when creating the DPB image.
Only the Vulkan backend makes sense; When not a Vulkan backend or a single queue family, it is `MaxValue` (decoder degenerates to a family exclusive).

### false

```csharp
bool SupportsVideoProfileIndependent => false;
```

设备是否已启用 video-maintenance1 能力（Vulkan `VK_KHR_video_maintenance1` 的
`videoMaintenance1` 特性）。启用后 DPB 图像可带
`VK_IMAGE_CREATE_VIDEO_PROFILE_INDEPENDENT_BIT_KHR`，绕过「flags 属于驱动格式支持集的子集」
检查（VUID-06811），使 per-plane 视图所需的 MUTABLE_FORMAT 在支持集 flags=0 的驱动上仍合法。
非 Vulkan 后端恒 `false`。默认 false（未覆写该属性的实现按不支持处理）。

### IsInitialized

```csharp
bool IsInitialized { get; }
```

Whether the device has been initialized (shared device created).

### InitializeAsync

```csharp
Task InitializeAsync(CancellationToken ct = default);
```

Ensure the GPU device context is ready (binding device / query capability).
Interface contract: Returns `CompletedTask` (non-pseudo-asynchronous) when only performing synchronous COM capability queries.

**Parameters**

- `ct`: Cancel token.

**Returns**: Device-ready tasks (achieving `CompletedTask` when no I/O is achieved).

### GetCapabilities

```csharp
GpuDeviceCapabilities GetCapabilities();
```

Obtain GPU device capability (pure memory query, synchronized consumption).

**Returns**: Device capability snapshot.
