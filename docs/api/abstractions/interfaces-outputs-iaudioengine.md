---
title: "IAudioEngine"
type: "interface"
namespace: "LingFan.Media.Abstractions"
source: "src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Outputs/IAudioEngine.cs"
generated: true
generator: "scripts/gen-api.mjs"
symbols: ["IAudioEngine", "IsWarm", "Warmup", "WarmupAsync"]
lang: "en-US"
---
# IAudioEngine

Source: [`IAudioEngine.cs`](https://github.com/MoFeng-02/LingFan.Media/blob/main/src/Infrastructure/LingFan.Media.Abstractions/Interfaces/Outputs/IAudioEngine.cs)

Audio engine (Infrastructure-level long-term native resource). Represents the "unique in-process, shared across playback sessions" underlying audio subsystem connection,
Strictly layered with `IAudioOutput` (Session level, each `OpenAsync` new creation).

## Declaration

```csharp
namespace LingFan.Media.Abstractions;

public interface IAudioEngine : IDisposable, IAsyncDisposable
```

## Remarks

**Why is this layer needed?**: On some platforms, the audio subsystem incurs a one-time cold start overhead when the first audio stream is established in a process (typical example is Windows WASAPI: the first `IAudioClient.Initialize` trigger audiodg.exe pull). The scope of this overhead is the **operating system audio engine** rather than a playback session, so it must be borne once by a long-lifecycle object rather than being paid repeatedly for each session.

**DI Lifecycle**:* *Singleton**. Consistent with the tiered paradigm of GPU devices—`ID3D11Device`/`VkDevice` are Singleton shares, while `SwapChain`/`RenderTarget` are Session-level; Corresponding to audio: **Engine/device endpoint handle is Singleton, `IAudioOutput` is Transient**. Never raise the Session state object (holding the playback thread, buffer, volume) to Singleton.

**Coupling with Session**: Zero. `IAudioOutput` Does not reference this interface, nor does it depend on its internal native objects; The two only collaborated indirectly through the **process-level side effect** of "operating system audio engine is hot." Multitrack playback (N concurrent sessions) naturally allows DIs to each start new/dispose independently, without pollution and without manual reference counting.

**Call timing is determined by the host**: The library only exposes capabilities and does not manage "when to warm up." The host should call `WarmupAsync` during the startup/loading screen to absorb cold start costs; If not called, the original behavior is maintained (the cost falls on the first playback).

**Failure Semantics**: Failure to warm up is always considered "unwarmed"; host startup must never be interrupted, nor will subsequent playback be affected (the official playback path will still fully initialize the audio).

## Members

### IsWarm

```csharp
bool IsWarm { get; }
```

Whether the audio engine is in a hot state (preheating successful and long-term resources still active).

### Warmup

```csharp
void Warmup();
```

Synchronize preheat of the audio engine. Idempotent: Repeated calls return directly.

It will block calling threads until cold start completes (at the second level). Do not call from UI threads; UI host, please use `WarmupAsync`.

### WarmupAsync

```csharp
Task WarmupAsync(CancellationToken ct = default);
```

Asynchronous preheating of the audio engine. Idempotent: Repeated calls return directly (if prewarmed, the same ongoing operation is reused).

**Parameters**

- `ct`: Cancel token. Canceling only &lt;b&gt;aborts the wait&lt;/b&gt;; delivered native initializations will not be rolled back.

**Returns**: Tasks completed when warm-up is completed (or completed directly in the hot state); For failure semantics, see remarks (considered unwarmed, does not interrupt host startup).
