---
title: "IMediaPlayerFactory"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayerFactory.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IMediaPlayerFactory", "Create"]
lang: "en-US"
---
# IMediaPlayerFactory

Source: [`IMediaPlayerFactory.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayerFactory.cs)

Player factory interface.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IMediaPlayerFactory
```

## Remarks

工厂自身为 Singleton（无状态）。每次 Create() 返回新实例（Session 级，Transient）。

`Create(IMediaDemuxerFactory, IVideoDecoderFactory, IAudioDecoderFactory, ISubtitleDecoderFactory?)` 重载显式指定后端组，
供中间件 / 高级消费方手动组合或运行时回退使用——该重载只依赖契约接口，不引用任何具体后端，严守依赖倒置。

## Members

### Create

```csharp
IMediaPlayer Create();
```

Create a new IMediaPlayer instance (parse the monolithic factory registered in DI).

**Returns**: Newly created player instance (Session level, media not open).

### Create

```csharp
IMediaPlayer Create(
    IMediaDemuxerFactory demuxerFactory,
    IVideoDecoderFactory? videoDecoderFactory,
    IAudioDecoderFactory? audioDecoderFactory,
    ISubtitleDecoderFactory? subtitleDecoderFactory = null);
```

Create a new IMediaPlayer instance using the explicitly specified backend group factory (demuxer + video/audio/subtitle decoder).
Used for manually assembling backends (such as `IBackendRegistry` for a selected backend group), without relying on DI's default monolithic factory parsing.

Video and audio provide at least one path; Throw `ArgumentException` when double null.

**Parameters**

- `demuxerFactory`: Unpackager factory (registered backend Singleton stateless service).
- `videoDecoderFactory`: Video decoder factory (optional; null = pure audio assembly, video pipeline not created).
- `audioDecoderFactory`: Audio decoder factory (optional; null = pure video assembly, audio pipeline not created, main clock runs system clock).
- `subtitleDecoderFactory`: Subtitle Decoder Factory (optional; Some backends do not provide subtitle decoding, sending null).

**Returns**: Use a new player instance for the specified backend group (Session level, media not open).
