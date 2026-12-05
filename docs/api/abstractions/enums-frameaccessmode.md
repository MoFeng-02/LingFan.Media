---
title: "FrameAccessMode"
type: "enum"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Enums/FrameAccessMode.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["FrameAccessMode", "ReadOnlyBorrow", "OwnedTransfer", "SharedReference"]
lang: "en-US"
---
# FrameAccessMode

Source: [`FrameAccessMode.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Enums/FrameAccessMode.cs)

Frame access mode (neutral enumeration). Declare access rights and release responsibilities for the current frame wrapper or export handle.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public enum FrameAccessMode
```

## Remarks

`ReadOnlyBorrow`: Released by the provider (pipeline/source), cannot be held across threads or calls, invalidated after callback return or next write—read-only consumption of callback parameters.

`OwnedTransfer`: Released by the current holder, can be held across calls within a single owner, invalidated after Dispose — pipeline backbone frame and import source lifetime pinning.

`SharedReference`: Each holder returns a reference, allowing cross-thread holding. The underlying resources are released after the final release—Clone products, frames in Retain pinning, and exit descriptors with lifetime pinning.

ReadOnlyBorrow does not grant life extension; Extending lifespan requires using the visible Retain/Clone channel.

## Values

| Value | Description |
| --- | --- |
| `ReadOnlyBorrow` | Read-only borrowing: read-only, synchronous copying, no release, no cross-call holding; The provider reclaimed the resource after a callback return or the next write. |
| `OwnedTransfer` | Ownership transfer: The current holder is the sole owner and must be released when used up; Release cascaded underlying resources (when no other references exist). |
| `SharedReference` | Shared references: underlying resources are pinned by reference counting, and current holders hold one copy; Only after using up and releasing one's own share does the last portion of resources truly unleash. |
