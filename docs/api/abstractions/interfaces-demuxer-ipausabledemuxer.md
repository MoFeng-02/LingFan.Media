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

Optional capability: pause pass-through for demuxers that carry their own playback clock (e.g., VLC's integrated demuxer + decoder).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IPausableDemuxer
```

## Remarks

Pull-style demuxers (FFmpeg/MF, etc.) do not need this capability: pausing is naturally achieved by the buffer layer ceasing to read, and there is no free-running internal clock.
Backends that deliver frames via callbacks and whose internal clock free-runs must pass pause through; otherwise they keep decoding and dropping frames while paused, and the timeline jumps ahead on resume.

The player probes for this capability via pattern matching on the Pause/Play path and calls it; implementations must be idempotent (repeated calls with the same state have no side effects).

## Members

### SetPaused

```csharp
void SetPaused(bool paused);
```

Sets the pause state of the internal playback clock.

**Parameters**

- `paused`: true pauses the internal clock and frame delivery; false resumes.
