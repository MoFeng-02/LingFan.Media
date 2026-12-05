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

The decoder natively decodes its output (D3D11 shared handle / Linux dma_buf / AHardwareBuffer / IOSurface) via this bridge and imports it as the current renderer's GPU-API texture (`IGpuTextureResource`), achieving zero-copy upload. Like `IGpuDeviceContext`, it is an Abstractions neutral bridge, strictly adhering to dependency inversion—the decoding backend does not backreference renderer assemblies, nor is it aware of the specific details of GPU-API binding creation (VkImage creation is done by the producer).

**Ability self-report + dual criterion for behavioral side effects**: `TryImport` Returns `false` when the extension is unavailable, native handles are invalid, or import fails. The caller must decode the software and count it in CPU copy statistics.

**Asynchronous Policy**: `TryImport` is a synchronous native call—GPU texture import without I/O await; Implements synchronization without async (padding means pseudo-asynchronous).

**Multiple registration matching criteria**: When multiple producers register for the same ApiType, the consumer takes the first registration order match (registration order is priority).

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

FD ownership (Linux dma_buf): When returning `false`, the producer must close all enabled fds carried by the source (based on PlaneFds, including Handle); When returning `true`, FD is closed after consumption by the importer (single responsible party, no double insurance).

**Parameters**

- `source`: Decode native output descriptions (handle / size / format / slice).
- `texture`: On success, the renderer's GPU-API texture (&lt;see cref="IGpuTextureResource"/&gt;) is granted, and the caller acquires ownership; On failure&lt;see langword="null"/&gt;.

**Returns**: `true`=zero-copy import successful; `false`=Not available, the caller returns to soft resolution.

### IsImportSupported

```csharp
bool IsImportSupported(GpuFrameImportKind kind) => false;
```

Preflight: Whether this producer supports importing native decoding outputs of specified types (the decoder decides whether to enable the corresponding zero-copy path accordingly).

**Division of labor with `TryImport`**: This method is a pre-enable capability test (for example, the Android decoder determines AHB import feasibility before configuring to ImageReader Surface), avoiding decoder rebuild costs on paths destined to fail; `TryImport` Still the behavior criterion imported at runtime.

Default implementation conservatively returns `false`: Failure to explicitly declare support is considered unsupported, and the decoder accordingly does not enable the corresponding zero-copy path.

**Requirements for Producers**: Producers supporting a certain `GpuFrameImportKind` must override this method and return `true` according to actual capabilities; This precheck must be consistent with the platform/type gating of `TryImport`, and TryImport will still provide backup during runtime.

**Parameters**

- `kind`: Decode native output types.

**Returns**: `true`=Supports importing this type (corresponding zero-copy path can be enabled).

### null

```csharp
byte[]? DecodeAdapterLuidHint => null;
```

Decoder device alignment prompt (optional): The producer declares which GPU the decoder-side shared handle should come from, allowing the decoder to align the adapter before creating its own decoder device, ensuring cross-API imports fall on the same GPU.

**Purpose**: Importing shared handles across GPUs/vendors will be rejected by the driver. Most renderers allow free card selection (for example, Vulkan aligns LUID to decoder); However, some rendering contexts are pinned to specific GPUs by the platform—typically Windows WGL: the GPU of the monitor where the GL context bound window is located, and the renderer cannot move it. At this point, the alignment direction must be reversed, and the decoding device moves closer to the GPU where the rendering context is located. This property is the neutral channel for this realignment.

**Semantics**: Returns an 8-byte adapter LUID (little-endian, and DXGI_ADAPTER_DESC1. LUID consistency) indicates that the decoding device is recommended to be placed on this adapter; Returning `null` means no alignment requirement (the decoder retains its own pick strategy). The prompt is **suggestion, not mandatory**: The decoder must first verify that the target adapter has the required decoding capability; if not, it ignores the prompt and falls back according to its own strategy.

**Asynchronous Policy**: Synchronous properties (pure query or lightweight native calls, no I/O await). The default implementation returns `null`.
