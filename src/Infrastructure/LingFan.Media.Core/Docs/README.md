# LingFan.Media.Core

The playback engine. It turns a demuxer, a decoder set, a renderer, and an audio output into a running `IMediaPlayer` session — clock, queues, frame pacing, and all.

## What it is

This is where the actual pipeline lives, assembled from contracts only. It never references a concrete backend or GPU API; those arrive through DI.

- `MediaPlayer` — the `IMediaPlayer` implementation: open, play, pause, seek, stop, events.
- `MediaPlayerFactory` — assembles a session from whatever the container provides.
- `MediaSession` — one open media instance and its owned resources.
- `VideoPipeline` / `AudioPipeline` / `SubtitleProcessor` — per-stream processing, decoding, and delivery.
- `MediaClock` / `Synchronizer` — the master clock and A/V synchronization.
- `FrameQueue` / `SampleQueue` / `FramePool<T>` / `BufferManager` — bounded queues, pooling, and buffer accounting.

## How to use it

You do not register this package explicitly. `AddLingFanMedia()` registers `IMediaPlayerFactory` and `IMediaPlayer`; resolve the player and drive it through the contract:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();

var factory = provider.GetRequiredService<IMediaPlayerFactory>();
await using var player = factory.Create();

await player.OpenAsync(new FileMediaSource("movie.mp4"));
await player.PlayAsync();
```

`IMediaPlayer` is transient — every resolve gives you an independent session.

## Design notes

- **Synchronous pipeline, asynchronous I/O.** `OpenAsync`, `SeekAsync`, and `StopAsync` take a `CancellationToken`; per-frame work (`Present`, `Submit`, decode) does not, because it must not allocate or await on the hot path.
- **Frames are borrowed.** A `VideoFrame` handed to a consumer is valid only for the duration of that callback. Copy it if you need to keep it.
- **No hidden blocking.** Async methods here either do real I/O or return a completed task; none of them block a thread behind the scenes.
- **AOT compatible.** Sealed types, no reflection, no dynamic activation.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the architecture.
