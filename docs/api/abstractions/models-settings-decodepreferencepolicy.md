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

Decoding preference strategy: Use the "decoding cost score" to determine whether content exceeds the software's real-time decoding capability, thereby deciding whether to "prioritize hardware acceleration."
Cost score = Width x High x Frame rate x Coding complexity weight x Bitdepth weight.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public static class DecodePreferencePolicy
```

## Remarks

Judging only by resolution criteria will miss high frame rate (1440p@120) and high complexity encoding (AV1/HEVC). Costs are divided into three factors: comprehensive resolution, frame rate, encoding, and bit depth: units are weighted pixels per second. The software decoding cost for 10-bit is about 1.3 times that of 8-bit, with common ranges from about 200 million for 1080p@60 H265 to about 800 million for 4K@60 H265, with a default threshold of 300 million near 2K@60 H265.

Semantics are "Preferred Hardware" rather than "Forced": This strategy only decides whether hardware decoding should be attempted. Whether it can actually be done depends on whether GPU device context is available at runtime, and if hardware decimation fails, it must gracefully return to soft decoding. The user's intention to explicitly disable hardware acceleration always takes precedence—the policy does not override false in `EnableHardwareAcceleration`.

Pure static, non-reflective, and unallocated to meet AOT Zero Warning requirements.

## Members

### 300_000_000L

```csharp
public const long DefaultSoftwareDecodeThreshold = 300_000_000L;
```

Default software decoding capability threshold (cost score). Approximately equal to 2K (2560x1440) @ 60 H265 8-bit weighted values, serving as the default starting point for "recommended hard decryption"; Exceeding this is considered software decoding difficult in real time on typical CPUs.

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
