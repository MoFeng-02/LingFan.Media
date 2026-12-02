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

Semantic Convergence:

- `ReadOnlyBorrow`: Provider (pipeline/source) release; Cannot hold across threads or across calls;
Expires after the callback return or the next write. Corresponds to read-only consumption pullback parameters.
- `OwnedTransfer`: Released by current holders; Holders can hold across calls within a single owner; Dispose has failed.
Corresponding to pipeline backbone frame and import source lifetime pinning.
- `SharedReference`: Each holder returns a citation; Can be held across threads; Underlying resources are only released after the last release.
Corresponds to Clone products, frames in Retain pinning, and exit descriptors with lifetime pinning.

The semantics of existing read-only borrowing contracts remain unchanged: the ReadOnlyBorrow path does not gain lifetime extension rights due to this enumeration;
Extending lifespan requires using the visible Retain/Clone channel.

## Values

| Value | Description |
| --- | --- |
| `ReadOnlyBorrow` | Read-only borrowing: read-only, synchronous copying, no release, no cross-call holding; The provider reclaimed the resource after a callback return or the next write. |
| `OwnedTransfer` | Ownership transfer: The current holder is the sole owner and must be released when used up; Release cascaded underlying resources (when no other references exist). |
| `SharedReference` | Shared references: underlying resources are pinned by reference counting, and current holders hold one copy; Only after using up and releasing one's own share does the last portion of resources truly unleash. |
