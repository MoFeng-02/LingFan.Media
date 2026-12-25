---
title: "AudioPlaybackRate"
type: "class"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/AudioPlaybackRate.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["AudioPlaybackRate", "IsSupported"]
lang: "zh-CN"
---
# AudioPlaybackRate

源码: [`AudioPlaybackRate.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/AudioPlaybackRate.cs)

播放与时间拉伸共同支持的倍速范围。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public static class AudioPlaybackRate
```

## 成员

### 25f

```csharp
public const float Minimum = 0.25f;
```

最小倍速。

### 16f

```csharp
public const float Maximum = 16f;
```

最大倍速。

### IsSupported

```csharp
public static bool IsSupported(float value)
    => float.IsFinite(value) && value >= Minimum && value <= Maximum;
```

判断倍速是否为当前实现支持的有限正值。

**参数**

- `value`：待校验的倍速。

**返回**：倍速位于支持范围内时为 true。
