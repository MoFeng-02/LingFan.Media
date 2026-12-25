---
title: "IAudioTimeStretch"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioTimeStretch", "IsAvailable", "Rate", "Configure", "Process", "Flush", "Reset", "Reanchor", "ChangeRate", "tail"]
lang: "en-US"
---
# IAudioTimeStretch

Source: [`IAudioTimeStretch.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs)

Audio Tone Tone Time Stretch Engine (Double Speed Playback). Change the number of samples without changing the pitch.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioTimeStretch : IDisposable
```

## Remarks

**1-&gt;N semantics**: One input frame can produce 0..N output frames (internal buffer). Output frame
`Timestamp` / `Duration` Marked according to **original media time**
(Duration = output sample count / sample rate * Rate), `FrameCount` / `Data`
It is the actual sample after stretching. The caller feeds the master clock and output frame by frame by output frame, pushing forward on the original media by pressing Rate.

**Ownership**: `Process` Takes over and Disposes the input frame, returns a new frame list, which the caller returns or releases.

**Threads**: Only audio pipeline threads called, non-thread-safe; Pure CPU synchronous processing, no I/O, no async.

**Self-Reporting**: `IsAvailable` If false, the engine is unavailable. The caller must fall back to the disclosed speed limit and cannot assume speed is available.

## Members

### IsAvailable

```csharp
bool IsAvailable { get; }
```

Whether the engine is available (capability self-reported). Caller rollback limit when unavailable.

### Rate

```csharp
double Rate { get; set; }
```

Target speed (1.0 = pass-through). Synchronized by pipelines each turn from the master clock speed.

### Configure

```csharp
void Configure(int sampleRate, int channels, SampleFormat format);
```

Configure input format; Rebuild internal state when sampling rate/channel/sampling format changes.

### Process

```csharp
IReadOnlyList<AudioFrame> Process(AudioFrame frame);
```

Process one frame: take over and dispose the input frame, returning 0..N stretched frames (marked according to the original media time).
When rate=1.0, pass-through returns a single frame without changing the sample.

### Flush

```csharp
IReadOnlyList<AudioFrame> Flush();
```

End flush: output the residual stretch tail of the internal buffer (marked according to original media time).

### Reset

```csharp
void Reset();
```

Reset cross-position internal state (called after Seek/Flush call): Discard internal buffers and return to initial silence.

### Reanchor

```csharp
void Reanchor(TimeSpan nextInputTimestamp) => Reset();
```

Allow subsequent output to continue from the specified input timestamp; Buffered content must be delivered via Flush first.

**Parameters**

- `nextInputTimestamp`: Media timestamp of the first subsequent input frame.

### ChangeRate

```csharp
IReadOnlyList<AudioFrame> ChangeRate(double rate);
```

Deliver the old rate final frame and switch to the new rate, maintaining a continuous media timeline.

**Parameters**

- `rate`: New target speed.

**Returns**: Legacy frames that have not yet been delivered belong to the caller.
