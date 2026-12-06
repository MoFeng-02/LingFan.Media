# LingFan.Media.Consumers

Headless consumers. Use these when there is no window and no GPU — server-side processing, thumbnailing, transcoding pipelines, tests.

## What it is

- `AddHeadlessRenderer()` — registers `NoOpVideoRendererFactory` as the video renderer, so `MediaPlayer` runs without a window, a GPU device, or a `VideoView`.
- `AddSilentAudioOutput()` — registers a `NoOpAudioOutputFactory` that discards samples while keeping the clock pacing correct.
- `ProcessingFrameSink` — an `IHeadlessFrameConsumer` that receives frames for your own processing.
- `ProcessingAudioSink` — the audio equivalent.

## How to use it

Replace the renderer and audio output registrations with the headless ones:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddHeadlessRenderer()
        .AddSilentAudioOutput();

var factory = provider.GetRequiredService<IMediaPlayerFactory>();
await using var player = factory.Create();

var sink = new ProcessingFrameSink(onFrame: frame =>
{
    // frame is borrowed: use it here, copy it if you need to keep it
});

sink.Attach(player);

await player.OpenAsync(new FileMediaSource("movie.mp4"));
await player.PlayAsync();
```

`ProcessingFrameSink` also accepts `onGpu` and `onCpu` callbacks if you want to distinguish hardware and software frames. Call `sink.Detach()` when you are done, or dispose the sink.

Do not also call `AddD3D11Renderer()` or another GPU renderer — the headless registration is meant to be the only renderer.

## Design notes

- **No GPU device is created.** `AddHeadlessRenderer()` deliberately does not register `IGpuDeviceContext`, so hardware decoding paths that require a shared device will fall back to software.
- **Timing is preserved.** The silent audio output still consumes frames at real-time pace, so playback speed and A/V sync behave the same as with a real device.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the headless scenario.
