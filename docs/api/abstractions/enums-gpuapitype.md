---
title: "GPUApiType"
type: "enum"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Enums/GPUApiType.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["GPUApiType", "D3D11", "Vulkan", "Metal", "OpenGL", "Unknown"]
lang: "en-US"
---
# GPUApiType

Source: [`GPUApiType.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Enums/GPUApiType.cs)

GPU API type.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public enum GPUApiType : int
```

## Values

| Value | Description |
| --- | --- |
| `D3D11` | Direct3D 11（Windows）。 |
| `Vulkan` | Vulkan（Windows/Linux/Android）。 |
| `Metal` | Metal（macOS/iOS）。 |
| `OpenGL` | OpenGL (desktop compatible standby). |
| `Unknown` | Not self-reported (transition value). Implementation must override the self-reported real API; Consumers should consider this value unconfirmable and take a conservative approach (CPU readback or refusal of direct sourcing). |
