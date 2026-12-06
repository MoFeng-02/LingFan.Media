# LingFan.Media.Extensions

The entry point of the library. One call registers the core services and hands you a builder to attach backends, renderers, and audio outputs.

## What it is

`AddLingFanMedia()` registers the pieces that are always needed regardless of which engine you pick: the media stream factory, the format detector, the codec registry, the player factory, and the transient player itself. It also configures the HTTP clients used for network sources, including SSRF protection.

It does **not** register a demuxer backend. Until you add one, opening a source throws `MediaBackendUnsupportedException` — there is no implicit default engine.

## How to use it

```csharp
services.AddLingFanMedia(options =>
{
    options.EnableHardwareDecode = true;
})
.AddFFmpeg()          // or AddMediaFoundation() / AddVLCNative() / AddMediaCodec() / AddApple()
.AddD3D11Renderer()   // or AddVulkanRenderer() / AddOpenGLRenderer() / ...
.AddWasapiOutput();   // or AddOpenALOutput() / AddAAudioOutput() / ...
```

Then resolve and drive a player:

```csharp
var factory = provider.GetRequiredService<IMediaPlayerFactory>();
await using var player = factory.Create();
await player.OpenAsync(new FileMediaSource("clip.mp4"));
await player.PlayAsync();
```

### Optional: processing pipelines

Attach audio or video post-processing without writing a backend:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddHeadlessRenderer()
        .WithAudioPipeline(new AudioPipelineConfig
        {
            Effects = [new EqualizerEffect(frequency: 1000f, gain: 3f)],
        });
```

- `WithAudioPipeline(AudioPipelineConfig)` — effect chain plus mixer settings.
- `WithAudioTransforms(IReadOnlyList<Func<AudioFrame, AudioFrame>>, Action? reset = null)` — raw transform chain.
- `WithVideoPipeline(VideoPipelineConfig)` — scaling, color conversion, deinterlacing, frame-rate conversion.
- `WithVideoTransforms(...)` — raw transform chain.

## Not supported

`AddGStreamer()` and `AddWebRTC()` exist as fail-fast stubs: they throw `NotSupportedException` at registration time rather than failing later during playback. On Linux, use FFmpeg or VLC; WebRTC is out of scope.

## Design notes

- **Explicit composition.** You list exactly the pipeline you want. Nothing is discovered by scanning assemblies.
- **Named HTTP clients** `"LingFanMedia"` and `"LingFanMedia_Insecure"` are configured with connection pinning; the insecure client is only used when a source explicitly opts into relaxed certificate validation.
- **Logging is the host's job.** This layer depends only on `Microsoft.Extensions.Logging.Abstractions`.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the full setup guide.
