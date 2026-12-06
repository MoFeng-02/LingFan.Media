# LingFan.Media.Apple.Shared

Shared Apple platform primitives: CoreFoundation and CoreMedia structs, safe handles, and the runtime helpers that the Apple backend, GPU glue, and Metal renderer all build on.

## What it is

- `SafeCFTypeRef` / `SafeAppleObject` — `SafeHandle` wrappers so CoreFoundation and Objective-C objects are released deterministically.
- CoreMedia and CoreVideo structs — `CMTime`, `CMTimeRange`, `CMSampleTimingInfo`, `CGSize`, and friends.
- Core Audio structs — `AudioStreamBasicDescription`, `AudioBufferList`, `AudioComponentDescription`.
- Metal structs — `MTLRegion`, `MTLOrigin`, `MTLClearColor`.
- `AppleRuntime` / `AppleAvFoundation` — the P/Invoke surface for the Objective-C runtime and AVFoundation.

## How to use it

There is nothing to register. This is a support package; reference it only if you are writing Apple-specific code that needs the same interop primitives.

```csharp
using var cfRef = new SafeCFTypeRef(ptr);   // released on dispose
```

## Design notes

- **Handles, not `IntPtr`.** Every native object is wrapped so a missed release cannot leak.
- **Struct layouts match the platform ABI.** They are used directly across the P/Invoke boundary.
- **AOT compatible.** `[LibraryImport]`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Apple platform status.
