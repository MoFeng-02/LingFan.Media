---
title: "IBatchAudioSubmit"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Outputs/IBatchAudioSubmit.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IBatchAudioSubmit", "SubmitBatch"]
lang: "en-US"
---
# IBatchAudioSubmit

Source: [`IBatchAudioSubmit.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Outputs/IBatchAudioSubmit.cs)

Optional batch audio submission capability (performance optimization feature interface).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IBatchAudioSubmit
```

## Remarks

It is used to continuously submit multiple audio frames within a single STA cross-thread round trip, eliminating the fixed overhead of frame by frame `RunOnSta` blocking round trip, and enabling the audio supply rate to be delivered in real time.

Optional enhancement for `IAudioOutput`: Implementers implementing this interface support for batch commits, `AudioPipeline` probes via `is`, and reverts frame-by-frame `Submit` when not supported.

This interface evolves according to the principle of "only add, not change." Zero external references, relying only on this namespace type.

## Members

### SubmitBatch

```csharp
void SubmitBatch(IEnumerable<AudioFrame> frames);
```

Batch submit audio frames. The implementation should continuously write all frames (including necessary backpressure waiting) within a native/STA context, rather than making a cross-thread round trip for each frame.

**Failure Semantics**: Only when **backpressure timeout** (`TimeoutException`: buffer cannot be freed for a long time) is the frame downgraded to discard and continue to the next frame; Other exceptions (parameter errors such as channel count/sample rate/format mismatch) must bubble and interrupt the batch as is—silent swallowing turns configuration errors into continuous frame drops or noise, and the caller cannot see the root cause.

**Cancellation is not a failure**: Only when there is an abortion triggered by `CancellationToken` (`OperationCanceledException`, the normal exit path for Stop/Dispose) that the implementation should abandon the remaining frames and return as soon as possible; **must not** be treated as an error bubble; When the caller receives a normal return, it means the batch has been abandoned and treated as a normal exit, and cannot be considered a failure or a fail log based on this.

It does not take over frame ownership; the caller is responsible for releasing the frame after submission.

**Parameters**

- `frames`: Audio frame collection to be submitted (may contain null, implementation must be skipped).

### SubmitBatch

```csharp
void SubmitBatch(IEnumerable<AudioFrame> frames, CancellationToken ct);
```

Batch submission of audio frames (perceptible cancel tokens). The semantic is the same as `SubmitBatch(IEnumerable{AudioFrame})`, but when `ct` triggers cancellation, the implementation should promptly abandon blocking waiting (backpressure/render thread handshake) and return, allowing the caller (audio pipeline) to exit immediately upon Stop/Dispose and avoid exit pending.

After canceling triggering, the implementation should **return normally** as soon as possible (internally swallowing `OperationCanceledException`), without throwing exceptions to the caller: frames not written (including those already queued but not confirmed) are uniformly handled by the caller as "abandoned for this batch," and normal returns **not** carry the guarantee of "all writes." Parameter class errors still bubble as per `SubmitBatch(IEnumerable{AudioFrame})` rules.

**Parameters**

- `frames`: Audio frame collection to be submitted (may contain null, implementation must be skipped).
- `ct`: Cancel token (triggered when off/stopped).
