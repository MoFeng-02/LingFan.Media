---
title: "IMediaDemuxer"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Demuxer/IMediaDemuxer.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IMediaDemuxer", "OpenAsync", "Tracks", "Metadata", "ReadPacketAsync", "SeekAsync", "Close"]
lang: "en-US"
---
# IMediaDemuxer

Source: [`IMediaDemuxer.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Demuxer/IMediaDemuxer.cs)

Unwrapper interface. Put the container (MP4/MKV/... ) is split into independent orbital packets.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IMediaDemuxer : IMediaComponent
```

## Remarks

Interfaces are defined in Abstractions, and actual implementations (such as FFmpegDemuxer) are in the Backends module.

Inherits from IMediaComponent, with two release paths: Dispose() + DisposeAsync().

Thread safety: Tracks/Metadata after OpenAsync can be read across threads; ReadPacketAsync/SeekAsync cannot be called concurrently.

## Members

### OpenAsync

```csharp
Task OpenAsync(IMediaStream stream, CancellationToken ct = default);
```

Open the media stream to perform format detection and track parsing.

**Parameters**

- `stream`: Media data stream.
- `ct`: Cancel token.

**Returns**: Tasks that end when format detection and orbital resolution are complete.

### Tracks

```csharp
IReadOnlyList<MediaTrack> Tracks { get; }
```

List of parsed tracks.

### Metadata

```csharp
MediaMetadata Metadata { get; }
```

Container metadata.

### ReadPacketAsync

```csharp
ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default);
```

Read the next data packet. Returning null indicates the end of the stream.

**Parameters**

- `ct`: Cancel token.

**Returns**: Next packet; `null` indicates the end of the stream.

### SeekAsync

```csharp
Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default);
```

Locate to the specified location. `true` Only indicates "Location request accepted" and does not guarantee exact placement.

**返回值语义**：`true` 表示请求被接受、后续读取从新位置继续；容器通常只能定位到关键帧/块边界，**不等于**已精确落在 `position`。需要精确落点的一方必须读回实际位置确认，或自行丢弃目标时间之前的帧。

**失败语义**：容器本身不可定位时返回 `false`，不抛异常。

**状态语义**：已释放（`Dispose` / `DisposeAsync` 之后）时调用**必须**抛 `ObjectDisposedException`。「已创建但尚未 `OpenAsync`」与「`Close` 之后尚未释放」两种状态本接口**不统一规定**：实现可返回 `false`，也可抛 `InvalidOperationException`，但必须在自身文档写明所采用的一种；调用方不得依赖任何一侧的具体行为，应先保证 `OpenAsync` 成功、并在释放后不再调用。

**Parameters**

- `position`: Target location.
- `ct`: Cancel token.

**Returns**: `true` indicates that the positioning request was accepted (non-exact landing point); `false` indicates the container cannot be positioned.

### Close

```csharp
void Close();
```

Close the unwrapper.
