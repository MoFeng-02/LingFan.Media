---
title: "IShareableFrameResource"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Frames/IShareableFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IShareableFrameResource", "TryRetain", "Release"]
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

Threads: TryRetain and Release must be callable from any thread (atomic count).

Asynchronous policy: pure memory atomic operations, synchronous, no asynchronous signatures.

## Members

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
