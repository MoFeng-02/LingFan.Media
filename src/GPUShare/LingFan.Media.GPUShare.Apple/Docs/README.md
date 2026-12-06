# LingFan.Media.GPUShare.Apple

Apple GPU interop: `CVPixelBuffer` and `IOSurface` frame resources for the Metal render path.

## What it is

- `CVPixelBufferResource` — an `IFrameResource` wrapping a `CVPixelBuffer`, with the correct retain/release lifetime.
- `IOSurfaceResource` — an `IFrameResource` wrapping a bare `IOSurface` for paths that produce one directly.

Both are what the Metal renderer samples from, and both exist so that a decoded frame's lifetime is explicit rather than depending on the decoder's buffer pool.

## How to use it

There is nothing to register. This is a support package used by the Apple backend and the Metal renderer.

```csharp
using var resource = new CVPixelBufferResource(pixelBufferHandle, width, height, PixelFormat.Bgra32);
var surface = resource.IOSurfaceHandle;   // what Metal actually samples
```

## Design notes

- **Retain on construct, release on dispose.** The resource owns a reference, so the decoder can recycle its buffer immediately after handing the frame over.
- **`IOSurface` is the common denominator.** `CVPixelBuffer` is backed by one, which is why both types exist rather than only the former.
- **Apple support is on hold.** The implementation exists but has not been validated on real hardware.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
