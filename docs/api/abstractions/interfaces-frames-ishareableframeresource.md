---
title: "IShareableFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IShareableFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IShareableFrameResource", "RefCount", "TryRetain", "Release", "SetLastReleaseCallback"]
lang: "en-US"
---
# IShareableFrameResource

Source: [`IShareableFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IShareableFrameResource.cs)

Frame resources can be shared (optional capability interface). Implement frame resource support for reference counting and extended lifetime for this interface,
This is the underlying primitive for the frame-layer Retain and Clone operations.
The consumer uses pattern matching to detect this interface; If not implemented, sharing is not supported; deep copy or synchronous copy is required.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IShareableFrameResource : IFrameResource
```

## Remarks

Count semantics: count is 1 when created (held by the creator); TryRetain success adds one; Release minus one; When the count reaches zero, the underlying resource (including the lifetime pinning of the attached owner) is released.

Dispose is equivalent to releasing the reference held by the creator (idempotent); When there are other references, the underlying resources are not released; the final release is the actual release.

Lifetime pinning multiplexing import source LifetimeOwner paradigm: The resource attaches the import-period pinned owner to its own lifetime, and when the count reaches zero and releases, Dispose the owner together; No second lifetime mechanism was invented.

Frame pool overlap: When returning frames, if `RefCount` &gt;1 (still held by consumers), frameshells cannot be reset/reused.
The creator's copy must first be released and the shell restored, then retrieved after `SetLastReleaseCallback` releases the last reference.
This rule applies equally to CPU soft frames and GPU zero-copy frames—pre-reusing the shell during sharing allows consumers to read the next frame.

Threads: TryRetain and Release must be callable from any thread (atomic count).

Asynchronous policy: pure memory atomic operations, synchronous, no asynchronous signatures.

## Members

### RefCount

```csharp
int RefCount { get; }
```

Current reference count (1=Creator only; &gt;1 = Shared references exist; 0 = released). Read as an atomic snapshot.

Based on this, the frame pool is determined to be overlapping and suspended: count &gt;1 upon return, indicating that the consumer still holds it, and the shell cannot be reset or reused immediately.

### TryRetain

```csharp
bool TryRetain();
```

Try adding a citation. Returns false when the resource has been released or is not shareable.

### Release

```csharp
bool Release();
```

Release a reference. Release underlying resources when the count reaches zero. Must be successfully TryRetain or create a pair. Released returns false.

### SetLastReleaseCallback

```csharp
void SetLastReleaseCallback(Action callback);
```

Set the continuation when the last reference is zeroed; Called after releasing underlying resources (for re-reclaiming wiring suspended in overlapping frame pools).

After the continuation count is reset to zero and the underlying release is completed, it is synchronously called on the thread that triggered the last release.
Frame pools use it to return suspended frameshells (with pool) or release (without pool) after the last reference is released.

Implementations must not call continuation before the count reaches zero; Release after zeroing cannot be called again.

**Parameters**

- `callback`: Zero Continued Style. Repeated settings are based on the last time; Implementation must ensure at most one trigger.
