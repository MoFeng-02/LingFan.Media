---
title: "IPlatformServices"
type: "interface"
namespace: "LingFan.Media.Platforms"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IPlatformServices", "Platform", "SupportsHardwareDecode", "SupportsGPUInterop"]
lang: "en-US"
---
# IPlatformServices

Source: [`IPlatformServices.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Platforms/IPlatformServices.cs)

Describes hardware decoding and GPU interoperability paths connected to the platform.

## Declaration

```csharp
namespace LingFan.Media.Platforms;

public interface IPlatformServices
```

## Remarks

This interface only provides capability queries and does not create decoders or GPU devices. Specific examples are provided by
`IVideoDecoderFactory`, `IVideoRendererFactory` and
`IGpuDeviceContext` Manage to avoid duplicate device ownership and initialize lifecycles.

Capability attributes are platform-level path declarations and do not represent the current device, session configuration, or single-frame result.
Whether the session actually uses hard decryption depends on `IsHardwareAccelerated`,
zero-copy paths can fall back to CPU copy when the device, renderer, or configuration does not meet the conditions.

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

Whether the hardware decoding backend has been connected; This does not mean that every session actually uses hardware decoding.

### SupportsGPUInterop

```csharp
bool SupportsGPUInterop { get; }
```

Whether the interoperability path for decoding output to GPU rendering has been connected; Does not mean every frame follows that path.
