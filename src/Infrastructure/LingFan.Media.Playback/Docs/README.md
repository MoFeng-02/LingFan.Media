# LingFan.Media.Playback

Runtime backend selection and fallback. When more than one demuxer or decoder backend is registered, this package decides which one opens a given file — and moves on to the next one when the first cannot.

## What it is

- `BackendFallbackMediaPlayerFactory` — the `IMediaPlayerFactory` you get from `AddLingFanMedia()`. It also exposes `IBackendRegistry`, so you can inspect the registered backend set at runtime.
- `FallbackMediaPlayer` — an `IMediaPlayer` that walks the backend chain on `OpenAsync`.

Backends are grouped by name: a demuxer and the video/audio decoders registered under the same backend name form one group. Groups keep demuxer registration order as the fallback order. A demuxer with no same-named decoder is paired with the first registered decoder, because the container layer and the decode layer are orthogonal — a demuxer only produces compressed packets.

## How to use it

Nothing to register — it is wired up by `AddLingFanMedia()`. You influence it by choosing which backend extensions you chain and in what order:

```csharp
services.AddLingFanMedia(options =>
{
    options.PreferredBackend = "FFmpeg";   // optional: start the walk here
})
.AddMediaFoundation()   // tried first on Windows
.AddFFmpeg()            // then FFmpeg
.AddVLCNative()         // then VLC
.AddD3D11Renderer()
.AddWasapiOutput();
```

## How a backend gets picked

The starting point of the walk is not always the first group. Before opening, the factory checks, in order:

1. **Preferred backend** — `MediaOptions.PreferredBackend`, when set and matching a registered backend name (case-insensitive). This is the host's explicit choice, so it outranks both caches below. A name that matches nothing is logged once and ignored; it is a starting point, not a whitelist.
2. **Format memory** — the backend that last succeeded for this (container, video codec) pair. This is why the second MP4/H.264 file does not repeat the walk that the first one did.
3. **Source memory** — the backend that last succeeded for this exact source identifier.
4. **Otherwise** — start from the first group.

The walk wraps around, so a stale cache entry only costs a retry, never a failure. Both caches are filled from the real outcome of a successful open, using the codec reported by the session rather than the probe, so MP4/H.264 and MP4/H.265 are remembered separately.

## Design notes

- **Failure is explicit.** When every group fails, the player sets `State` to `Error`, raises `ErrorOccurred`, and then throws `MediaBackendUnsupportedException`. A caller that only listens to events and a caller that only catches exceptions both learn that the open failed.
- **Cancellation is not a fallback trigger.** An `OperationCanceledException` disposes the half-built session and propagates unchanged instead of trying the next backend.
- **Depends on contracts only.** This package references `Abstractions` and the DI abstractions; it never references a concrete backend.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported backend matrix.
