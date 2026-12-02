---
title: "IAudioTimeStretch"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Audio/IAudioTimeStretch.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioTimeStretch", "IsAvailable", "Rate", "Configure", "Process", "Flush", "Reset"]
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

**1-&gt;N Semantics**: Time stretching changes the number of samples; one input frame can produce 0..N output frames (internal buffer).
Output frames `Timestamp` / `Duration` are marked according to **Original Media Time**
(Duration = output sample count / sample rate * Rate), `FrameCount` / `Data`
This is the actual sample after stretching. The caller feeds the master clock and output frame by frame by output frame, allowing the original media to advance by pressing Rate.

**Ownership**: `Process` Takes over ownership of the input frame and disposes it, returning a new frame list (the caller is responsible for returning/releasing).

**Thread Model**: Single-threaded (audio pipeline thread) calls, non-thread-safe. Pure CPU synchronous processing, no I/O, no async.

**Self-Reporting**: `IsAvailable` If set to false, the engine is unavailable. The caller should revert to the disclosed speed limit, not falsely green.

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

Configure input formats (sample rate/channels/rebuild internal state when sampling format changes).

### Process

```csharp
IReadOnlyList<AudioFrame> Process(AudioFrame frame);
```

Process one frame: take over and dispose the input frame, returning 0..N stretched frames (original media time marking).
Rate=1.0 transmits (returns a single frame without changing the sample).

### Flush

```csharp
IReadOnlyList<AudioFrame> Flush();
```

End flush: outputs the stretch tail residual from the internal buffer (raw media time marking).

### Reset

```csharp
void Reset();
```

Resets the internal state of cross-location (called after Seek/Flush call), returns to the initial silent state, and does not reassign buffers.
