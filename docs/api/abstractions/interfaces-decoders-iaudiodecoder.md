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

**Package Ownership**: Assigned to the caller — the caller releases the package after DecodeAsync returns (pipeline unconditionally Disposes).
Implementations must consume or copy to own storage within the call and must not hold packages or their data views across calls.

**Parameters**

- `packet`: Packets to be decoded.

**Returns**: Decoded audio frames; `null` Indicates **No audio frames produced this time** (more data needed, stream is at the end,
or the package decoding failure can be skipped), ** does not mean the decoder is invalid—the caller cannot judge the entire decoder as a failure or discard it based on this,
Consistent with the null semantics of `DecodeAsync`.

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

Created by `Initialize`, MediaPlayer initializes the audio output device accordingly (WASAPI opens the device at a fixed rate).

**Timing**: `Initialize` After returning, this value is allowed to be 0 — currently cannot be determined from the bitstream (AAC/MP3 requires reading the first packet first). 0 is a valid state, not an error code. Do not throw exceptions or judge decoding failure based on this.

**Fulfillment Obligation**: Must be backfilled positive before the first audio frame output (before the first `DecodeAsync` returns a non-null frame); Delivering audio frames without backfilling is considered a breach of contract.

**Consumer Obligation**: When reading 0, the output device must be delayed and initialized only after the first audio frame arrives and the value is confirmed—handing over 0 to the output device triggers `ArgumentOutOfRangeException`.

### OutputChannels

```csharp
int OutputChannels { get; }
```

The actual number of channels output by the decoder (source channels, or resampling target channels).

The timing is the same as `OutputSampleRate`: `Initialize` returns and is allowed to be 0 (legal state), but must be backfilled to positive before the first audio frame is generated; When the consumer reads 0, it must delay initializing the output device itself and cannot judge it as a failure based on this.
