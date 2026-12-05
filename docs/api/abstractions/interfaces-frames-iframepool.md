---
title: "IFramePool"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IFramePool.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IFramePool", "Rent", "Return"]
lang: "en-US"
---
# IFramePool

Source: [`IFramePool.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IFramePool.cs)

Frame object pool interface. Allows components such as decoders to reuse frame instances, reducing allocation and GC load.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IFramePool<T> where T : class
```

## Remarks

**Threads**: `Rent` and `Return` must be callable from any thread—lease and return may occur on the decoding thread, pipeline thread, and UI thread respectively. Implementation requires built-in thread safety (such as the concurrency stack) and cannot require the caller to lock it.

**Ownership**: After `Rent`, frames belong to the caller; after `Return`, frames belong to the pool. The caller must not continue to access the frame after returning it (the pool resets its contents, and frames holding GPU/buffer resources are released).

**Lifecycle**: This interface itself does not bear the responsibility for pool release—whether the pool is implemented `IDisposable`, and how the two methods behave after release are declared by the implementation. Agreed lower limit: After release, `Return` must **directly release** incoming frames instead of pooling; `Rent` Allow the return of new instances (no exception throwing), causing delayed returns to degenerate into releases rather than leaks.

## Members

### Rent

```csharp
T Rent();
```

Rent a frame instance.

**Returns**: Reusable frame instances (new instances when the pool is empty); Ownership belongs to the caller, and after use, `Return` is required.

### Return

```csharp
void Return(T frame);
```

Return the frame instance to the pool.

While frame resources are pinned to shared references (with unreleased Retain or Clone references), Return cannot reset or release the resources of that frame; Frame shells and resources are suspended as a whole, and only after the last reference is released do they perform the actual return (pooling in, not pooling release). During the suspension period, the pool can rent a new shell without affecting pipeline operation. Those who hold the last reference and return the count status are guaranteed by the atomic reconciliation.

**Parameters**

- `frame`: Frames obtained from this pool &lt;see cref="Rent"/&gt;; After returning, no further visits are permitted.
