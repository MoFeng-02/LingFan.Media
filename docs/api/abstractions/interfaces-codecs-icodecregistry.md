---
title: "ICodecRegistry"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Codecs/ICodecRegistry.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ICodecRegistry", "IsCodecSupported", "GetDefaultVideoCodec", "GetDefaultAudioCodec"]
lang: "en-US"
---
# ICodecRegistry

Source: [`ICodecRegistry.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Codecs/ICodecRegistry.cs)

Codec registry contract (cross-layer sharing, zero external references).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface ICodecRegistry
```

## Remarks

提供容器格式 -&gt; 编解码器的静态映射查询，供后端自动选择
（`MediaOptions.EnableAutoBackendSelection`）与能力探测使用。

纯内存静态表，全部同步：无 I/O、无 await，实现返回普通 `bool` /
可空枚举，绝不包装为 `Task`（否则即伪异步）。

仅引用跨层枚举 `ContainerFormat` / `VideoCodec` / `AudioCodec`
（均为本契约层类型），零外部引用，依赖倒置严守。

## Members

### IsCodecSupported

```csharp
bool IsCodecSupported(ContainerFormat container, VideoCodec videoCodec);
```

Determine whether the specified container format supports the given video codec.

**Parameters**

- `container`: Container format.
- `videoCodec`: Video codec.

**Returns**: If supported, return `true`.

### IsCodecSupported

```csharp
bool IsCodecSupported(ContainerFormat container, AudioCodec audioCodec);
```

Determines whether the specified container format supports the given audio codec.

**Parameters**

- `container`: Container format.
- `audioCodec`: Audio codec.

**Returns**: If supported, return `true`.

### GetDefaultVideoCodec

```csharp
VideoCodec? GetDefaultVideoCodec(ContainerFormat container);
```

Gets the default video codec for the specified container format (unknown container returns `null`).

**Parameters**

- `container`: Container format.

**Returns**: Default video codec, or `null`.

### GetDefaultAudioCodec

```csharp
AudioCodec? GetDefaultAudioCodec(ContainerFormat container);
```

Get the default audio codec for the specified container format (unknown container returns `null`).

**Parameters**

- `container`: Container format.

**Returns**: Default audio codec, or `null`.
