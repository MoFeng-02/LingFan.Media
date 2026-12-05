---
title: "struct"
type: "record"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/FrameExportDescriptor.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["struct", "MemorySize", "MemoryOffset", "NativeImage", "NativeDeviceMemory", "NativeImageLayout", "NativeVkFormat", "NativeQueueFamilyIndex", "NativeImageUsage", "NativeImageTiling", "SubresourceIndex", "ArrayLayers", "DrmModifier", "DrmFourcc", "PlaneCount", "PlaneFds", "PlaneOffsets", "PlanePitches", "0"]
lang: "en-US"
---
# struct

Source: [`FrameExportDescriptor.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/FrameExportDescriptor.cs)

Neutral frame export descriptor (pure data value object). Describes a frame resource that can be imported by any downstream (own rendering pipeline, inference, synthesis).
Uses the shared surface descriptor structural blueprint: retains source format and color snapshots (without RGBA convergence), supports lifetime pinning and planar layout.

## Declaration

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

## Remarks

**Field semantic table (assigned by Kind, unique convention)**: The base table is the same as the shared surface descriptor. The Linux DmaBufFd row has a different convention—Handle=main fd, PlaneFds/PlaneOffsets/PlanePitches required, DrmModifier/DrmFourcc required, MemorySize as needed by import path. Out-of-table native fields remain at 0; the same field cannot carry two meanings, and consumers must first read Kind before dereference.

**Handle Lifetime**: When AccessMode=ReadOnlyBorrow, the handle belongs to the producer and is valid until the next export or release by the producer. Cross-call holding requires dup/CFRetain and responsibility; When AccessMode=SharedReference, the descriptor carries LifetimeOwner; downstream users dispose it and return a reference.

**LifetimeOwner Transfer Semantics** (same caliber as import source): After handing over, the caller cannot release it again; If the receiver fails to consume it, it must be disposed before returning; if successful, it is hooked to its own resource lifetime.

**Export = Import Symmetry**: This descriptor field corresponds one-to-one with GpuFrameImportSource, allowing downstream to be fed to your own pipeline by importing the source at once; The contract layer does not provide conversion methods (zero implementation); mapping is done one-time by the consumer side.

**Synchronous Access Protocol (Four steps, executed dynamically each time)**: 1 acquire—Semaphores model waits ConsumerWaitHandle, KeyedMutex model uses ConsumerAcquireKey to lock locks, None model requires platform explicit guarantee order; 2 use — sample/copy/inference; 3 signal—Semaphores model signal ConsumerSignalHandle, KeyedMutex model returns as ConsumerReleaseKey (acquiring without signal will permanently block producers); 4 release—release your own reference (SharedReference) or return it according to the borrowing agreement.

**Reference count and synchronous orthogonal**: Living resources do not mean the GPU has finished writing; The counter pipe has a CPU-side lifespan, and each access must still follow this protocol. Synchronous state does not solidify the frame-entering object—the descriptor carries the original handle (static), and wait/signal is a dynamic action for each access.

**Division of labor with shared surface descriptors**: the latter serves the host UI compositor path (RGBA convergence, source holds handle); This type is designed for any downstream (retaining source format and color, portable lifetime pinning). Both types coexist, with the backend filling one based on consumption scenarios.

**AOT Compatible**: readonly record struct, no reflection, no boxing path.

## Members

### MemorySize

```csharp
public ulong MemorySize { get; init; }
```

Number of bytes allocated to external memory for this frame (fill in according to import path).

### MemoryOffset

```csharp
public ulong MemoryOffset { get; init; }
```

Byte offset of this frame in external memory.

### NativeImage

```csharp
public nint NativeImage { get; init; }
```

Native image handle (meaning is uniquely determined by Kind).

### NativeDeviceMemory

```csharp
public nint NativeDeviceMemory { get; init; }
```

Native VkDeviceMemory handle (valid only for the corresponding Kind).

### NativeImageLayout

```csharp
public uint NativeImageLayout { get; init; }
```

Actual image layout (VkImageLayout value, must match the actual layout).

### NativeVkFormat

```csharp
public uint NativeVkFormat { get; init; }
```

Image VkFormat value.

### NativeQueueFamilyIndex

```csharp
public uint NativeQueueFamilyIndex { get; init; }
```

Index of the current queue family to which the image belongs.

### NativeImageUsage

```csharp
public uint NativeImageUsage { get; init; }
```

Image value of VkImageUsageFlags.

### NativeImageTiling

```csharp
public uint NativeImageTiling { get; init; }
```

Image VkImageTiling value.

### SubresourceIndex

```csharp
public int SubresourceIndex { get; init; }
```

Sub-resource index (texture array slices, non-array 0).

### ArrayLayers

```csharp
public int ArrayLayers { get; init; }
```

Number of array layers (default 1).

### DrmModifier

```csharp
public ulong DrmModifier { get; init; }
```

DRM format modifier (required for LinuxDmaBufFd).

### DrmFourcc

```csharp
public int DrmFourcc { get; init; }
```

DRM fourcc (required for LinuxDmaBufFd).

### PlaneCount

```csharp
public int PlaneCount { get; init; }
```

Number of planes (CPU multiplanes shared with dma_buf).

### PlaneFds

```csharp
public int[]? PlaneFds { get; init; }
```

Planewise fd (LinuxDmaBufFd is required; Failed exit must be closed to all opened fd).

### PlaneOffsets

```csharp
public uint[]? PlaneOffsets { get; init; }
```

Offset byte by plane.

### PlanePitches

```csharp
public uint[]? PlanePitches { get; init; }
```

Step width by plane.

### 0

```csharp
public bool IsValid => Handle != nint.Zero && Width > 0 && Height > 0;
```

Whether the handle is valid (not empty and of positive dimension); The full required criterion for Kind is shown in the field semantics table.
