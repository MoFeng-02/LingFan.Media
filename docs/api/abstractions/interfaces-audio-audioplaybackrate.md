---
title: "AudioPlaybackRate"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/AudioPlaybackRate.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["AudioPlaybackRate", "IsSupported"]
lang: "en-US"
---
# AudioPlaybackRate

Source: [`AudioPlaybackRate.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/AudioPlaybackRate.cs)

Playback and time stretch support speed ranges together.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public static class AudioPlaybackRate
```

## Members

### 25f

```csharp
public const float Minimum = 0.25f;
```

Minimum speed.

### 16f

```csharp
public const float Maximum = 16f;
```

Maximum speed.

### IsSupported

```csharp
public static bool IsSupported(float value)
    => float.IsFinite(value) && value >= Minimum && value <= Maximum;
```

Determines whether the multiplier rate is a finite positive value supported by the current implementation.

**Parameters**

- `value`: The speed to be verified.

**Returns**: True when the speed is within the supported range.
