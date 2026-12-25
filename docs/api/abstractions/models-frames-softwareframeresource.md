---
title: "SoftwareFrameResource"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/SoftwareFrameResource.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["SoftwareFrameResource", "Width", "Height", "Format", "Data", "ColorInfo", "Stride", "SetColorInfo", "TryRetain", "Release", "SetLastReleaseCallback", "TryCopy", "Dispose"]
lang: "en-US"
---
# SoftwareFrameResource

Source: [`SoftwareFrameResource.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Frames/SoftwareFrameResource.cs)

CPU memory frame resources. Implement `IFrameResource`.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public sealed class SoftwareFrameResource : ISoftwareFrameResource, IShareableFrameResource
```

## Remarks

**Why put it in Abstractions**: Backends.FFmpeg only references Abstractions, while its FFmpegVideoDecoder must create a SoftwareFrameResource in the software decoding path; Placing it in the Renderers module will make Backends inaccessible.

**Memory Ownership**: `Data` indicates the resource owns the memory. The FFmpeg software decoup copy path is first allocated and copied by av_frame_get_buffer into `Memory{T}`, then av_frame_free releases native frames; Regular paths are rented/returned from ArrayPool to reduce GC pressure (about 60 frames per second at 60fps); Under zero-copy paths, `Data` directly maps native reference counts to buffers, with lifecycle controlled by the neutral `IDisposable` owner, and this layer does not depend on any backend types.

`Dispose` Return the ArrayPool buffer or release the owner of the zero-copy (native reference count minus one).

**AOT Compatible**: sealed class, non-reflective, ArrayPool is a built-in API at runtime.

## Members

### Read

```csharp
public int RefCount => System.Threading.Volatile.Read(ref _refCount);
```

Current reference count (1=Creator only; &gt;1 = Shared references exist; 0 = released).

### Width

```csharp
public int Width { get; }
```

Inherits documentation from its base contract.

### Height

```csharp
public int Height { get; }
```

Inherits documentation from its base contract.

### Format

```csharp
public PixelFormat Format { get; }
```

Inherits documentation from its base contract.

### Data

```csharp
public Memory<byte> Data { get; }
```

CPU memory data (ownership, provided at the base by ArrayPool, external or native reference count buffers).

### Data

```csharp
public ReadOnlyMemory<byte> ReadOnlyData => Data;
```

Read-only view of CPU memory data. Borrow callbacks should read pixels through this property.

Always use this property when reading; Production and standalone copies can be written via `Data`.

### ColorInfo

```csharp
public VideoColorInfo? ColorInfo { get; internal set; }
```

Frame color space description (can be empty; Passed through by the decoder, the rendering side selects YUV-&gt;RGB matrix, default when null).

### Stride

```csharp
public int Stride { get; set; }
```

Number of row bytes (stride) on plane 0. `0` means not specified—data is a compact layout (width x bytes per pixel); The actual stride passed to the native buffer via zero-copy path may have alignment padding greater than the compact line width, forcing renderers to copy line by line.

### Read

```csharp
public bool IsDisposed => System.Threading.Volatile.Read(ref _refCount) <= 0;
```

Inherits documentation from its base contract.

### Constructor

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format, int dataLength);
```

Create instances from `ArrayPool{T}` Leased memory to reduce GC pressure.

The caller writes data via `Data`.`Span`; Automatically returns the array to `ArrayPool{T}` during Dispose.

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `dataLength`: Required data length (in bytes). The actual leased array may be longer, but &lt;see cref="Data"/&gt; only contains the first &lt;paramref name="dataLength"/&gt; bytes.

### Constructor

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format, Memory<byte> data);
```

Create instances using externally provided `Memory{T}` (do not rent ArrayPool).

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `data`: Externally provided data (owned by the caller, not released when Disposed).

### SetColorInfo

```csharp
public void SetColorInfo(VideoColorInfo? colorInfo) => ColorInfo = colorInfo;
```

Set production color metadata for decoders and independent copies to write; Borrowing Fang Jing `ColorInfo` Read-only access.

**Parameters**

- `colorInfo`: Color space description.

### Constructor

```csharp
public SoftwareFrameResource(int width, int height, PixelFormat format,
    Memory<byte> data, int stride, IDisposable dataOwner);
```

Zero-copy construction: `data` directly maps native reference count buffers, with lifecycle controlled by `dataOwner`.

**Parameters**

- `width`: Frame width (pixels).
- `height`: Frame height (pixels).
- `format`: Pixel format.
- `data`: Data view mapped to native memory (without copying).
- `stride`: Number of row bytes on plane 0 (native buffer actual stride, may include alignment padding).
- `dataOwner`: Native memory owner (neutral&lt;see cref="IDisposable"/&gt;, backend passes in reference count handle). When Disposing, the owner is released, and the native reference count is minus one; Once the owner is released, access to &lt;see cref="Data"/&gt; is prohibited.

### TryRetain

```csharp
public bool TryRetain();
```

Add a shared reference (atom). Released returns false.

### Release

```csharp
public bool Release();
```

Release a reference (atom). Releasing underlying memory upon zeroing and triggering the final release of the continuation.

### SetLastReleaseCallback

```csharp
public void SetLastReleaseCallback(Action callback) => _onLastRelease = callback;
```

Set the continuation when the last reference is zeroed (frame pool overlap, hang re-recovery, and wiring wiring; Called after zeroing and releasing the underlying layer).

### TryCopy

```csharp
public bool TryCopy(out IFrameResource? copy);
```

CPU memcpy copy (preserve format/stride/layout), resulting in independently owned new resources.

### Dispose

```csharp
public void Dispose() => Release();
```

Release the creator's reference (equivalent to `Release`; Only after resetting to zero does the underlying layer be released).
