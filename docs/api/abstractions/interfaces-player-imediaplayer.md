---
title: "IMediaPlayer"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayer.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IMediaPlayer", "OpenAsync", "PlayAsync", "PauseAsync", "StopAsync", "SeekAsync", "State", "Position", "Duration", "Volume", "IsMuted", "PlaybackRate", "Mode", "Session", "StateChanged", "ErrorOccurred", "PositionChanged", "SubtitleReceived", "AudioDataAvailable", "VideoFrameAvailable", "VideoDroppedFrames"]
lang: "en-US"
---
# IMediaPlayer

Source: [`IMediaPlayer.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Player/IMediaPlayer.cs)

Top-level media player interface.

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IMediaPlayer : IDisposable, IAsyncDisposable
```

## Remarks

Thread safety: Public methods are thread-safe and can be called by any thread.

**CancellationToken propagation strategy**: OpenAsync / StopAsync / SeekAsync accept CT; PlayAsync / PauseAsync intentionally do not accept — these two methods do not provide cancellation in their signatures, and the implementation may still involve waiting (seek reset, pipeline start/stop). Failure is reported via `ErrorOccurred` rather than relying on a cancellation token.

## Members

### OpenAsync

```csharp
Task OpenAsync(IMediaSource source, CancellationToken ct = default);
```

Open the media source. Support cancellation.

**Repeated Opening**: When a session already exists on the instance, this method first releases all resources from the previous session before assembling a new session, without requiring the caller to stop or release it first.

**Released**: Thrown `ObjectDisposedException` when the instance is released.

**Parameters**

- `source`: Media source.
- `ct`: Cancel token.

**Returns**: Represents the task that opens the operation; Throws exceptions on failure (fatal error channel, see `ErrorOccurred` remarks).

### PlayAsync

```csharp
Task PlayAsync();
```

Start playback (pure memory state transition, no CT).

**Preconditions**: the media source must be successfully opened and the state must be ready (Idle)/Paused/Stopped/Ended. Calling while unopened or in Opening/Buffering/Error throws `InvalidOperationException` (no pipeline started, no state changed).

**Replay semantics**: calling from Ended/Stopped replays from the beginning (rewinds to the start, resets and restarts the pipelines); calling from Paused resumes at the pause point.

**Idempotence**: repeated calls while Playing return immediately without restarting the pipelines.

**Failure semantics**: guard rejections throw (no error event); failures during startup are reported via `ErrorOccurred` and are not thrown.

**Returns**: Represents the task that plays the start operation; Failures during startup are reported by `ErrorOccurred`.

### PauseAsync

```csharp
Task PauseAsync();
```

Pause playback (pure memory state transition, no CT).

**Returns**: Represents a task that pauses state transitions.

### StopAsync

```csharp
Task StopAsync(CancellationToken ct = default);
```

Stop playing. No blocking, no waiting for pipeline threads to exit; `ct` Currently not accepted (reserved bit).

**Stop semantics**: only issues a stop request and returns an already-completed Task. It **ignores `ct`** and does not wait for decode/render threads to actually exit — stopping completes asynchronously. The parameter is retained so that a future "waiting stop" can land without breaking the signature.

**Stop effects**: terminates buffer prefetching and clears the buffers (no further packet reads after stop); the clock is reset to zero. Calling `PlayAsync` after stop replays from the beginning (same orchestration as replay from Ended).

Callers therefore must not treat this method's return as proof that "pipeline threads have stopped"; when that guarantee is needed, wait explicitly or call `OpenAsync` again.

**Parameters**

- `ct`: Cancel tokens (reserved bits, currently implemented not accepted, see remarks).

**Returns**: Tasks completed immediately after issuing a stop request; **No** means the pipeline thread has exited.

### SeekAsync

```csharp
Task SeekAsync(TimeSpan position, CancellationToken ct = default);
```

Locate to the specified location. Support cancellation.

**Failure Semantics**: Location failure must be **thrown an exception** instead of silent return—implementing the implementation of first triggering `ErrorOccurred`(`SeekFailed`) and then throwing the original exception; only then can the call handle only the exception or subscribe to only the event.

**Prerequisite**: The media source must have been successfully opened and the status is not Opening/Error—at this point, there is no locative decapsurer available, so positioning cannot be performed. Violates prerequisites by throwing `InvalidOperationException` (Guard refusals, no error events, no clock or buffer).

**Accuracy**: The upper layer only promises "positioning request sent," and the placement accuracy is determined by the decapsulator (see the return semantics of `IMediaDemuxer.SeekAsync`).

**Parameters**

- `position`: Target location.
- `ct`: Cancel token.

**Returns**: Tasks representing positioning operations; Location failed to throw an exception (see remarks).

### State

```csharp
MediaState State { get; }
```

Current playback status.

### Position

```csharp
TimeSpan Position { get; }
```

Current playback position (read from Clock).

### Duration

```csharp
TimeSpan Duration { get; }
```

Total media time.

### Volume

```csharp
float Volume { get; set; }
```

Volume (0.0~1.0).

### IsMuted

```csharp
bool IsMuted { get; set; }
```

Whether to mute.

### PlaybackRate

```csharp
float PlaybackRate { get; set; }
```

Playback rate (1.0 = normal).

The audio domain is extended by tuning and time preservation to support speed multiplier, while the video domain is displayed at the zoomed master clock, with both domains operating independently. Sessions with audio tracks are anchored to the master clock by audio commit progress, and stretching causes the commit rhythm to scale at double speed.

**Capability Rollback**: When the time stretch engine is unavailable (e.g., unregistered backend for stretching), session speeds with audio tracks are temporarily disabled, enabling record alert disclosure; Pure video sessions are not affected.

**Value constraint**: must be a finite value greater than 0; NaN, infinity, and negative values are explicitly rejected by implementation (throwing `ArgumentOutOfRangeException`).

### Mode

```csharp
ProcessingMode Mode { get; set; }
```

Headless / server-side processing mode (default `RealTime`, switchable `Fastest`).
When setting `Fastest`, audio-video synchronization is disabled, and headless audio output is not throttled in real time,
All video frames are released directly, suitable for batch processing scenarios where transcoding or offline ML are faster and better.
Can be set before or after `OpenAsync`; Set to take effect immediately after opening (synchronized memory operation, no I/O).

### Session

```csharp
IMediaSession? Session { get; }
```

Current playback session (null when not open).

### StateChanged

```csharp
event EventHandler<MediaStateChangedEventArgs> StateChanged;
```

State change event.

Only state migration is notified, without carrying error details; Illegal/ignored migrations will not trigger this event.

### ErrorOccurred

```csharp
event EventHandler<MediaErrorEventArgs> ErrorOccurred;
```

Error event.

Only report errors, **no implicit state changes**: After receiving it, subscribers must not assume `State` has changed to `Error`.

Fatal errors have another channel—`OpenAsync` throws an exception and the implementation sets the state to `Error`. At this point, both this event and `StateChanged` will occur, but **the order of these two is not guaranteed**; subscribers must handle it individually and cannot infer causality based on order.

### PositionChanged

```csharp
event EventHandler<TimeSpan> PositionChanged;
```

Location change event.

### SubtitleReceived

```csharp
event EventHandler<SubtitleFrame?> SubtitleReceived;
```

Subtitle frame arrival event (null = no active subtitles, UI clears display).

### AudioDataAvailable

```csharp
event Action<AudioFrame>? AudioDataAvailable;
```

Audio sampled data arrival event (for consumption by visualizers such as AudioVisualizer).
**synchronously triggered** by the audio pipeline before each frame is submitted to output (audio pipeline thread),
Subscriber **read-only borrowing** incoming `AudioFrame`: The required data must be synchronized within the callback
(PCM bytes / sample format / sample rate / number of channels), **Do not dispose, do not hold references to this frame across threads**.
Does not trigger when not subscribed (zero additional overhead).

The event parameter is contract layer type `AudioFrame`, compliant with zero external references.

### VideoFrameAvailable

```csharp
event Action<VideoFrame>? VideoFrameAvailable;
```

Video frame arrival events (for consumption such as Skia soft rendering Presenter).
**Synchronously triggered** when the video pipeline branches at `SyncAction.Present` and the UI is subscribed (Skia mode)
(Video pipeline thread), subscriber ** can only borrow incoming `VideoFrame` from ** read-only**: the required data must be synchronized and copied within the callback
(Pixel buffer / width / pixel format), **Do not Dispose, do not hold the frame reference across threads**.
When unsubscribed (D3D11 native GPU mode), the pipeline is directly presented to the attached shared SwapChain, preventing this event from being triggered and maintaining zero additional overhead.

The event parameter is contract layer type `VideoFrame`, compliant with zero external references.

### VideoDroppedFrames

```csharp
long VideoDroppedFrames { get; }
```

Cumulative video frame loss (diagnostic/observable, read-only). Including the final frame of playback that was judged as Drop by the synchronizer rather than rendered.
