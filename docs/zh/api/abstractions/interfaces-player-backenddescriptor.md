---
title: "BackendDescriptor"
type: "record"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/BackendDescriptor.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["BackendDescriptor", "Name", "Demuxer", "VideoDecoder", "AudioDecoder", "SubtitleDecoder"]
lang: "zh-CN"
---
# BackendDescriptor

源码: [`BackendDescriptor.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/BackendDescriptor.cs)

一个已注册后端的只读描述（工厂接口集合，非实例）。
由 `IBackendRegistry` 按 DI 注册顺序聚合，供中间件 / 高级消费方查看与选定后端。

## 声明

```csharp
namespace LingFan.Media.Abstractions;

public sealed record BackendDescriptor(
    string Name,
    IMediaDemuxerFactory Demuxer,
    IVideoDecoderFactory? VideoDecoder,
    IAudioDecoderFactory? AudioDecoder,
    ISubtitleDecoderFactory? SubtitleDecoder);
```

**参数**

- `Name`：后端友好名（如 "FFmpeg" / "MediaFoundation" / "VLC"）。
- `Demuxer`：解封装器工厂接口。
- `VideoDecoder`：视频解码器工厂接口（可选；未注册任何视频解码后端时为 null，该组仅承载音频）。
- `AudioDecoder`：音频解码器工厂接口（可选；未注册任何音频解码后端时为 null，该组仅承载视频）。
- `SubtitleDecoder`：字幕解码器工厂接口（可选；仅部分后端注册）。

## 备注

持有的是 **工厂接口**（DI 解析的 Singleton 无状态服务），**不是** player / 后端实例。

命中某个后端组后，应把这些工厂接口交给
`Create(IMediaDemuxerFactory, IVideoDecoderFactory, IAudioDecoderFactory, ISubtitleDecoderFactory?)`
去创建 Session 级对象。**lookup（接口）与 instance（实例）不可混淆。**

视频与音频解码能力相互独立：纯视频装配（无声画面/帧处理）与纯音频装配（音乐/录音播放）
都是合法组合，音视频媒体只是两者的叠加。分组层保证至少一路解码能力存在（双 null 的组不产出）。
