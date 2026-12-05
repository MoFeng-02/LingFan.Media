---
title: "IAudioDecoder"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Decoders/IAudioDecoder.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioDecoder", "Initialize", "DecodeAsync", "FlushAsync", "Reset", "Codec", "OutputSampleRate", "OutputChannels"]
lang: "en-US"
---
# IAudioDecoder

Source: [`IAudioDecoder.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Decoders/IAudioDecoder.cs)

Audio decoder interface.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioDecoder : IMediaComponent
```

## Remarks

Single-threaded use (pipeline threads), non-thread safe. The hot path method does not have a CancellationToken.

## Members

### Initialize

```csharp
void Initialize(AudioCodec codec, AudioSettings settings);
```

Parametric configuration: Find and open codecs.

**Parameters**

- `codec`: Audio codec.
- `settings`: Audio configuration (including stream time base and optional resampling target format).

### DecodeAsync

```csharp
ValueTask<AudioFrame?> DecodeAsync(MediaPacket packet);
```

Decode a data packet. No CancellationToken (hot path).

**Parameters**

- `packet`: Packets to be decoded.

**Returns**: 解码出的音频帧；`null` 表示**本次未产出音频帧**（需要更多数据、流已到尾，
或该包解码失败可跳过），**不代表**解码器失效——调用方不得据此判定整体失败或丢弃解码器，
与 `DecodeAsync` 的 null 语义一致。

### FlushAsync

```csharp
ValueTask<AudioFrame?> FlushAsync();
```

Refresh the internal buffer and remove the remaining frames.

**Returns**: One remaining audio frame in the buffer; Returning `null` indicates that the buffer has been exhausted.

### Reset

```csharp
void Reset();
```

Reset decoder state (called after Seek).

### Codec

```csharp
AudioCodec Codec { get; }
```

Current codec.

### OutputSampleRate

```csharp
int OutputSampleRate { get; }
```

Decoder's actual output sampling rate (source sampling rate, or resampled target sampling rate).

由 `Initialize` 建立，MediaPlayer 据此初始化音频输出设备（WASAPI 以固定率开设备）。

**时序**：`Initialize` 返回后本值允许为 0——此刻尚无法从码流判定（AAC/MP3 需先读到首个数据包）。0 是合法状态，不是错误码，不得据此抛异常或判定解码失败。

**实现义务**：必须在首个音频帧产出前（首次 `DecodeAsync` 返回非 null 帧之前）回填为正；回填未发生就交出音频帧属于实现违约。

**消费方义务**：读到 0 时必须自行延迟初始化输出设备，待首个音频帧到达、本值确定后再初始化——把 0 交给输出设备会触发 `ArgumentOutOfRangeException`。

### OutputChannels

```csharp
int OutputChannels { get; }
```

The actual number of channels output by the decoder (source channels, or resampling target channels).

时序与 `OutputSampleRate` 相同：`Initialize` 返回后允许为 0（合法状态），须在首个音频帧产出前回填为正；消费方读到 0 时必须自行延迟初始化输出设备，不得据此判定失败。
