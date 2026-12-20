# LingFan.Media.GPUShare.Android

Android GPU interop: `AHardwareBuffer` wrapping and `EGLImage` import.

## What it is

- `AndroidHardwareBufferFrameResource` — an `IFrameResource` that owns an `AHardwareBuffer` and releases it deterministically.
- `EglImageInterop` — creates and destroys the `EGLImage` that a GLES context samples from.

## How to use it

There is nothing to register. This is a support package used by the MediaCodec backend and the OpenGLES renderer.

```csharp
using var resource = new AndroidHardwareBufferFrameResource(ahbHandle, width, height, PixelFormat.Rgba32);
```

## Design notes

- **Display-level objects.** An `EGLImage` belongs to the EGL display, not the device, so import needs the surface display rather than a factory-level GPU context.
- **Explicit lifetime.** The hardware buffer is reference-counted by the OS; the frame resource is what guarantees it is released exactly once.
- **AOT compatible.** Explicit JNI and P/Invoke, no reflection.
- **Decode-side bridge lives in the backend.** The GLES/EGL→AHB bridge is part of `Backends.MediaCodec` (its only consumer); this package stays pure `net10.0`, so desktop consumers need no Android workload.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the Android zero-copy path.
