---
title: "DecodePreferencePolicy"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Models/Settings/DecodePreferencePolicy.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["DecodePreferencePolicy", "ComputeScore", "ExceedsSoftwareDecodeCapability", "BitDepthOf"]
lang: "zh-CN"
---
# DecodePreferencePolicy

源码: [`DecodePreferencePolicy.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Models/Settings/DecodePreferencePolicy.cs)

解码偏好策略：以「解码成本分」判断内容是否超出软件解码的实时能力，从而决定是否「优先硬件加速」。
成本分 = 宽 x 高 x 帧率 x 编码复杂度权重 x 位深权重。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public static class DecodePreferencePolicy
```

## 备注

只看分辨率的判据会漏掉高帧率（1440p@120）与高复杂度编码（AV1/HEVC），成本分综合分辨率、帧率、编码与位深三者：单位为加权像素/秒，10-bit 的软件解码成本约为 8-bit 的 1.3 倍，常见档位从 1080p@60 H265 的约 2 亿到 4K@60 H265 的约 8 亿，默认阈值 3 亿落在 2K@60 H265 附近。

语义为「优先硬件加速」（PreferHardware）而非「强制」：本策略只决定硬解是否应被尝试，能否真正硬解取决于运行时是否有可用的 GPU 设备上下文，且硬解失败时必须优雅回落软解。用户显式关闭硬件加速的意图始终优先——策略不会覆盖 `EnableHardwareAcceleration` 的 false。

纯静态、无反射、无分配，符合 AOT 零警告要求。

## 成员

### 300_000_000L

```csharp
public const long DefaultSoftwareDecodeThreshold = 300_000_000L;
```

默认软件解码能力阈值（成本分）。约等于 2K (2560x1440)@60 H265 8-bit 的加权值，作为「建议优先硬解」的默认起点；超过即视为软件解码在典型 CPU 上难以实时。

### ComputeScore

```csharp
public static long ComputeScore(VideoTrackInfo? info, VideoCodec? codec);
```

计算视频轨道的解码成本分（加权像素/秒）。返回 0 表示信息不足（如轨道信息为空）。

**参数**

- `info`：视频轨道详情（宽/高/帧率/像素格式）。
- `codec`：视频编码；未知时按基准权重计。

### ExceedsSoftwareDecodeCapability

```csharp
public static bool ExceedsSoftwareDecodeCapability(VideoTrackInfo? info, VideoCodec? codec, long? threshold = null);
```

内容是否超过软件解码实时能力阈值（应优先硬件加速）。

**参数**

- `info`：视频轨道详情。
- `codec`：视频编码。
- `threshold`：阈值；null 使用 &lt;see cref="DefaultSoftwareDecodeThreshold"/&gt;。

### BitDepthOf

```csharp
public static int BitDepthOf(PixelFormat format) => format switch;
```

像素格式的位深（视频域：10-bit 格式记 10，其余记 8）。

**参数**

- `format`：像素格式。

**返回**：位深：10-bit 格式返回 10，其余返回 8。
