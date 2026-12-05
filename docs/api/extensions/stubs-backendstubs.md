---
title: "WebRTCOptions"
type: "class"
namespace: "LingFan.Media.Extensions"
source: "src/Infrastructure/LingFan.Media.Extensions/Stubs/BackendStubs.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["WebRTCOptions", "EnableHardwareDecode"]
lang: "en-US"
---
# WebRTCOptions

Source: [`BackendStubs.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Extensions/Stubs/BackendStubs.cs)

WebRTC 后端配置选项（桩；该后端不支持，类型仅用于保持 API 形状）。

## Declaration

```csharp
namespace LingFan.Media.Extensions;

public sealed class WebRTCOptions
```

## Members

### EnableHardwareDecode

```csharp
public bool EnableHardwareDecode { get; set; } = true;
```

Whether hardware decoding is enabled (default true).
