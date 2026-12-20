---
title: "IPausableDemuxer"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Demuxer/IPausableDemuxer.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IPausableDemuxer", "SetPaused"]
lang: "en-US"
---
# IPausableDemuxer

Source: [`IPausableDemuxer.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Demuxer/IPausableDemuxer.cs)

可选能力：内部自带播放时钟的解封装器（如 VLC 一体化解封装+解码）的暂停透传。

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IPausableDemuxer
```

## Remarks

拉式解封装器（FFmpeg/MF 等）无需此能力：暂停由缓冲层停止读取天然实现，内部无自走时钟。
回调推帧且内部时钟自走的后端必须透传暂停，否则暂停期内部继续解码丢帧、恢复时时间线跳前。

播放器在 Pause/Play 路径经 pattern matching 探测并调用；实现须幂等（重复同态调用无副作用）。

## Members

### SetPaused

```csharp
void SetPaused(bool paused);
```

设置内部播放时钟的暂停态。

**Parameters**

- `paused`: true 暂停内部时钟与帧交付；false 恢复。
