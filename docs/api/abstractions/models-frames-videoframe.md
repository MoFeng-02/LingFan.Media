---
title: "VideoFrame"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoFrame.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["VideoFrame", "Width", "Height", "Format", "Resource", "Timestamp", "Duration", "KeyFrame", "ColorInfo", "RotationDegrees", "IsDisposed", "AccessMode", "DataOwner", "TryRetain", "Release", "TryClone", "TryCopy", "Reset", "Dispose", "BorrowedVideoFrame"]
lang: "en-US"
---
# VideoFrame

Source: [`VideoFrame.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/VideoFrame.cs)

Video frame. Achieve `IDisposableFrame`, cascade release `Resource`.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public class VideoFrame : IDisposableFrame
```

## Remarks

Frame ownership transfer semantics: Decoder -&gt; FrameQueue -&gt; Renderer.

When Disposing, you must cascade and release IFrameResources (GPU textures/CPU memory) to prevent resource leaks.

The property uses the internal set,`Reset` method for the decoder to reuse frame instances (framepooling).

## Members

### Width

```csharp
public int Width { get; internal set; }
```

Frame width (pixels).

### Height

```csharp
public int Height { get; internal set; }
```

Frame height (pixels).

### Format

```csharp
public PixelFormat Format { get; internal set; }
```

Pixel format.

### Resource

```csharp
public IFrameResource? Resource { get; internal set; }
```

Frame resource (`SoftwareFrameResource`=CPU memory, or GPU texture=zero-copy handle).

Actual resources can be filled with null (unfilled shells in the pool), `Reset`.
The consumer accesses via pattern matching; nulls do not cause NRE.

### Timestamp

```csharp
public TimeSpan Timestamp { get; internal set; }
```

Display timestamps (PTS). Written by the decoder and video processor while owning frames.

### Duration

```csharp
public TimeSpan Duration { get; internal set; }
```

Frame duration. Written by the decoder and video processor while owning frames.

### KeyFrame

```csharp
public bool KeyFrame { get; internal set; }
```

Whether keyframes are available.

### ColorInfo

```csharp
public VideoColorInfo? ColorInfo { get; set; }
```

Frame color space description (can be empty; The rendering side selects the YUV-&gt;RGB matrix accordingly, and uses the default matrix when null, see `VideoColorInfo`).

### RotationDegrees

```csharp
public int RotationDegrees { get; internal set; }
```

Display rotation (degrees, 0/90/180/270). Given by container metadata (such as MP4 tkhd rotation matrix),
The decoder output pixels themselves do not rotate—the rendering side must rotate at this angle for display (width and height reversal is displayed at 90/270 degrees).

### IsDisposed

```csharp
public bool IsDisposed { get; private set; }
```

Inherits documentation from its base contract.

### AccessMode

```csharp
public FrameAccessMode AccessMode { get; internal set; } = FrameAccessMode.OwnedTransfer;
```

Access mode (default OwnedTransfer; TryRetain/TryClone post-SharedReference).

### DataOwner

```csharp
public IDisposable? DataOwner { get; internal set; }
```

Native ownership released with the frame (can be empty).

In zero-copy scenarios, it is used to pin native references such as decoder slices until frame release; Released in cascade with `Resource`.

### TryRetain

```csharp
public bool TryRetain();
```

Add a resource reference (atom) and mark this frame as a shared reference. Resource cannot be shared or released returns false.

This method rewrites the current frame wrapper `AccessMode` in place; This packaging may be shared by multicast,
Rewriting is visible only to all subscriptions holding the same package. Consumers who need to pass or release independently should switch to `TryClone`.

### Release

```csharp
public bool Release();
```

Release a resource reference. Resource not shareable returns false.

### TryClone

```csharp
public bool TryClone(out VideoFrame? clone);
```

Clone a frame to share the same resource (implicit a reference); Artifacts are not leased from the pool, and metadata values are copied. Returns false if unshareable.

Returns false when with external native pinning (`DataOwner` non-null, such as DXVA slice keep-alive for MF GPU-import):
Pinzing is not shared by reference counting; clones cannot inherit their lifespan; producing clones allows the clone to survive nailing, sampling, and overwriting memory.
Use `TryCopy` when independent copies are needed (deep copies do not rely on pinning); For local sharing `TryRetain` (same package still holds the nail).

### TryCopy

```csharp
public bool TryCopy(out VideoFrame? copy);
```

Copy one frame (delegate resource layer TryCopy, zero branches); The product is independently owned. Resource does not support copying, returns false.

The resource layer allows readback copies to change pixel formats (such as GPU frame readback to BGRA32 CPU copies), producing frameframes in the shell
Width, height, and pixel format are self-reported truthfully with the product resources, without using the original frame GPU format, ensuring consistency between the shell and the assets.

### Constructor

```csharp
public VideoFrame(int width, int height, PixelFormat format, IFrameResource resource,
    TimeSpan timestamp, TimeSpan duration, bool keyFrame, VideoColorInfo? colorInfo = null,
    int rotationDegrees = 0, IDisposable? dataOwner = null);
```

Initialize a new instance of `VideoFrame`.

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `resource`: Frame resources (CPU memory or GPU textures).
- `timestamp`: Display timestamps (PTS).
- `duration`: Frame duration.
- `keyFrame`: Whether keyframes are available.
- `colorInfo`: Color space description (can be left empty).
- `rotationDegrees`: Display rotation angle (0/90/180/270).
- `dataOwner`: Native ownership released with the frame (can be empty).

### Constructor

```csharp
public VideoFrame();
```

Non-parameter constructor (for FramePool factory to create empty shells).

For use only by frame object pools. The caller must populate the actual data using `Reset`.

### Reset

```csharp
public void Reset(int width, int height, PixelFormat format, IFrameResource? resource,
    TimeSpan timestamp, TimeSpan duration, bool keyFrame, VideoColorInfo? colorInfo = null,
    int rotationDegrees = 0, IDisposable? dataOwner = null);
```

Resets frame state for reuse by FramePool.
Release the old resource, set the new property value, and reset IsDisposed.

**Parameters**

- `width`: Frame width.
- `height`: Frame height.
- `format`: Pixel format.
- `resource`: Frame resource.
- `timestamp`: Display timestamps.
- `duration`: Frame duration.
- `keyFrame`: Whether keyframes are available.
- `colorInfo`: Color space description (can be left empty).
- `rotationDegrees`: Display rotation angle (0/90/180/270).
- `dataOwner`: Native ownership released with the frame (can be empty).

### Dispose

```csharp
public virtual void Dispose();
    public BorrowedVideoFrame(VideoFrame source) : base(source);
    public override void Dispose();
```

Release frame resources, cascade release `Resource`.
