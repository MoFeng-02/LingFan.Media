---
title: "IMediaPlayerFactory"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayerFactory.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IMediaPlayerFactory", "Create"]
lang: "zh-CN"
---
# IMediaPlayerFactory

源码: [`IMediaPlayerFactory.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayerFactory.cs)

播放器工厂接口。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public interface IMediaPlayerFactory
```

## 备注

工厂自身为 Singleton（无状态）。每次 Create() 返回新实例（Session 级，Transient）。

新增 `Create(IMediaDemuxerFactory, IVideoDecoderFactory, IAudioDecoderFactory, ISubtitleDecoderFactory?)` 重载以显式指定后端组，
供中间件 / 高级消费方手动组合或运行时回退使用——该重载只依赖契约接口，不引用任何具体后端，严守依赖倒置。

## 成员

### Create

```csharp
IMediaPlayer Create();
```

创建新的 IMediaPlayer 实例（解析 DI 中已注册的单体工厂）。

**返回**：新创建的播放器实例（Session 级，未打开媒体）。

### Create

```csharp
IMediaPlayer Create(
    IMediaDemuxerFactory demuxerFactory,
    IVideoDecoderFactory? videoDecoderFactory,
    IAudioDecoderFactory? audioDecoderFactory,
    ISubtitleDecoderFactory? subtitleDecoderFactory = null);
```

创建新的 IMediaPlayer 实例，使用显式指定的后端组工厂（demuxer + 视频/音频/字幕解码器）。
用于手动组合后端（如 `IBackendRegistry` 选定的某个后端组），不依赖 DI 默认的单体工厂解析。

视频与音频至少提供一路；双 null 时抛 `ArgumentException`。

**参数**

- `demuxerFactory`：解封装器工厂（已注册后端的 Singleton 无状态服务）。
- `videoDecoderFactory`：视频解码器工厂（可选；null = 纯音频装配，视频管线不创建）。
- `audioDecoderFactory`：音频解码器工厂（可选；null = 纯视频装配，音频管线不创建，主时钟走系统时钟）。
- `subtitleDecoderFactory`：字幕解码器工厂（可选；部分后端不提供字幕解码，传 null）。

**返回**：使用指定后端组的新播放器实例（Session 级，未打开媒体）。
