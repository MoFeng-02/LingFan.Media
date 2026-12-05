---
title: "DecodePreferencePolicy"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Settings/DecodePreferencePolicy.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["DecodePreferencePolicy", "ComputeScore", "ExceedsSoftwareDecodeCapability", "BitDepthOf"]
lang: "en-US"
---
# DecodePreferencePolicy

Source: [`DecodePreferencePolicy.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Settings/DecodePreferencePolicy.cs)

解码偏好策略：以「解码成本分」判断内容是否超出软件解码的实时能力，从而决定是否「优先硬件加速」。
成本分 = 宽 x 高 x 帧率 x 编码复杂度权重 x 位深权重。

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public static class DecodePreferencePolicy
```

## Remarks

只看分辨率的判据会漏掉高帧率（1440p@120）与高复杂度编码（AV1/HEVC），成本分综合分辨率、帧率、编码与位深三者：单位为加权像素/秒，10-bit 的软件解码成本约为 8-bit 的 1.3 倍，常见档位从 1080p@60 H265 的约 2 亿到 4K@60 H265 的约 8 亿，默认阈值 3 亿落在 2K@60 H265 附近。

语义为「优先硬件加速」（PreferHardware）而非「强制」：本策略只决定硬解是否应被尝试，能否真正硬解取决于运行时是否有可用的 GPU 设备上下文，且硬解失败时必须优雅回落软解。用户显式关闭硬件加速的意图始终优先——策略不会覆盖 `EnableHardwareAcceleration` 的 false。

纯静态、无反射、无分配，符合 AOT 零警告要求。

## Members

### 300_000_000L

```csharp
public const long DefaultSoftwareDecodeThreshold = 300_000_000L;
```

默认软件解码能力阈值（成本分）。约等于 2K (2560x1440)@60 H265 8-bit 的加权值，作为「建议优先硬解」的默认起点；超过即视为软件解码在典型 CPU 上难以实时。

### ComputeScore

```csharp
public static long ComputeScore(VideoTrackInfo? info, VideoCodec? codec);
```

Calculate the decoding cost of video tracks (weighted pixels per second). Returning 0 indicates insufficient information (e.g., track information is empty).

**Parameters**

- `info`: Video track details (width/height/frame rate/pixel format).
- `codec`: Video encoding; If unknown, calculate based on the baseline weight.

### ExceedsSoftwareDecodeCapability

```csharp
public static bool ExceedsSoftwareDecodeCapability(VideoTrackInfo? info, VideoCodec? codec, long? threshold = null);
```

Whether the content exceeds the software decoding real-time capability threshold (hardware acceleration should be prioritized).

**Parameters**

- `info`: Video track details.
- `codec`: Video encoding.
- `threshold`: Threshold; null uses &lt;see cref="DefaultSoftwareDecodeThreshold"/&gt;.

### BitDepthOf

```csharp
public static int BitDepthOf(PixelFormat format) => format switch;
```

Bit depth for pixel format (video field: 10 for 10-bit format, 8 for others).

**Parameters**

- `format`: Pixel format.

**Returns**: Bit depth: 10 returns 10 in 10-bit format, 8 for others.
