---
title: "IPlatformServices"
type: "interface"
namespace: "LingFan.Media.Platforms"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IPlatformServices", "Platform", "SupportsHardwareDecode", "SupportsGPUInterop", "CreateHardwareDecoder", "GetGPUContext"]
lang: "en-US"
---
# IPlatformServices

Source: [`IPlatformServices.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs)

Platform service interface. Provides platform-level support for backend and renderers.

## Declaration

```csharp
namespace LingFan.Media.Platforms;

public interface IPlatformServices
```

## Remarks

Platform Service Responsibilities:

- Hardware decoding bridging — converts platform hardware output (D3D11VA / VAAPI / VideoToolbox / MediaCodec) into `IFrameResource`.
- GPU resources are shared across APIs—such as D3D11 -&gt; Vulkan-&gt; OpenGL.
- System media API integration—such as Windows Media Foundation.
- Device enumeration — audio devices, display devices.
- Power management — prevents sleep during playback.

Range: `CreateHardwareDecoder` and `GetGPUContext` are unrealized factory seams (thrown `NotSupportedException`).
Actual hardware decoding/GPU interoperability is provided by the backend of each platform (Windows D3D11VA, Linux VAAPI, macOS/iOS VideoToolbox, Android MediaCodec), without going through this interface;
`SupportsHardwareDecode`/`SupportsGPUInterop` indicate that the corresponding backend path has been connected, regardless of whether the factory seams are realized.
Capability attributes are platform-level path declarations and do not represent the current device, session configuration, or single frame result. Whether the session actually uses hardware decryption is based on `IsHardwareAccelerated`.
zero-copy paths can fall back to CPU copy when the device, renderer, or configuration does not meet the conditions.

AOT compatibility: interface definitions are non-reflective, implemented as sealed classes.

## Members

### Platform

```csharp
OSPlatform Platform { get; }
```

Current platform.

### SupportsHardwareDecode

```csharp
bool SupportsHardwareDecode { get; }
```

Whether hardware decoding is supported. Indicates that the current platform has connected to available hardware decoding backend paths, but does not mean that every session actually uses hardware decoding.

### SupportsGPUInterop

```csharp
bool SupportsGPUInterop { get; }
```

Whether GPU interoperability is supported (resource sharing across APIs). Indicates that the current platform has connected to zero-copy or shared resource paths for decoding output to GPU rendering, but does not indicate that specific devices or frames follow this path.

### CreateHardwareDecoder

```csharp
IVideoDecoder? CreateHardwareDecoder(VideoCodec codec);
```

Create a platform hardware decoder.

Stake—throw `NotSupportedException`.
The actual hardware decryption is provided by the backend of each platform (Windows D3D11VA, Linux VAAPI, macOS/iOS VideoToolbox, Android MediaCodec), without being created by the factory.

**Parameters**

- `codec`: Video codec type.

**Returns**: Hardware decoder instance (reserved return bit; The current stub implements a permanent throw exception and does not return null, see remarks).

### GetGPUContext

```csharp
object? GetGPUContext(GPUApiType type);
```

Get GPU context.

Stake—throw `NotSupportedException`.
GPU devices are shared by Singleton, but SwapChain / CommandQueue are session-level.

**Parameters**

- `type`: GPU API types (D3D11 / Vulkan / Metal / OpenGL).

**Returns**: GPU context objects (such as ID3D11Device / VkDevice / Metal device objects) are explicitly cast at runtime without reflection.
