---
title: "ISubtitleDecoderFactory"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Decoders/ISubtitleDecoderFactory.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["ISubtitleDecoderFactory", "Create", "CreateAsync"]
lang: "en-US"
---
# ISubtitleDecoderFactory

Source: [`ISubtitleDecoderFactory.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Decoders/ISubtitleDecoderFactory.cs)

Subtitle decoder factory interface.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface ISubtitleDecoderFactory
```

## Remarks

与 IVideoDecoderFactory / IAudioDecoderFactory 对称：

工厂按流（MediaTrack）创建对应的 ISubtitleDecoder 实例。

Singleton 工厂，每次 Create() 返回新实例。

优先使用 `CreateAsync`（对称一致性、支持 CT；为需要 I/O 的字幕源预留异步通道）。

## Members

### Create

```csharp
ISubtitleDecoder Create(MediaTrack track);
```

Create a decoder instance based on the subtitle track (press track. SubtitleCodec preset).

**Parameters**

- `track`: Subtitle track.

**Returns**: Newly created subtitle decoder instance (codec preset by track).

### CreateAsync

```csharp
Task<ISubtitleDecoder> CreateAsync(MediaTrack track, CancellationToken ct = default);
```

Asynchronously create decoder instances based on subtitle tracks (by track. SubtitleCodec preset).

**Parameters**

- `track`: Subtitle track.
- `ct`: Cancel token.

**Returns**: Newly created subtitle decoder instance.
