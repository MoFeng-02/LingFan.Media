# LingFan.Media.Abstractions

The contract layer of LingFan.Media. It defines every interface, enum, and frame type that the rest of the library speaks in, and it references nothing but the base class library.

## What it is

This package is the shared vocabulary between the core player, the backends, and the renderers. Because all of them depend on these types and not on each other, you can replace a decoder, a GPU renderer, or an audio output without touching playback logic.

- **Player surface** — `IMediaPlayer`, `IMediaPlayerFactory`, `MediaState`, `MediaErrorCode`.
- **Backend contracts** — `IMediaDemuxer`, `IVideoDecoder`, `IAudioDecoder`, `ISubtitleDecoder`, plus their factories.
- **Source contracts** — `IMediaSource`, `IMediaStream`.
- **Frame contracts** — `VideoFrame`, `AudioFrame`, `IFrameResource`, `IGpuTextureResource`, `IGpuFrameProducer`.
- **Output contracts** — `IVideoRenderer`, `IAudioOutput`, `IRenderTarget`, `IGpuDeviceContext`.
- **Neutral enums** — `PixelFormat`, `SampleFormat`, `GPUApiType`, `ColorStandard`, `RenderHandleType`, and friends. Platform types are never leaked as concrete classes; differences travel as an `nint` handle plus a neutral enum.

## Do I register anything?

No. There is nothing to register — this package only contains declarations. It arrives transitively as a dependency of every other LingFan.Media package, and your own extension code can depend on it directly to stay decoupled from concrete engines.

```csharp
// Not needed, and not possible: no DI extensions live here.
// Just reference the package and code against the interfaces.
public sealed class MyConsumer
{
    public MyConsumer(IMediaPlayer player) => _player = player;
}
```

## Design notes

- **Zero external references.** No GPU, no codec, no UI framework, no platform SDK. This keeps the contract layer legal for every consumer.
- **Only additive changes.** The surface grows; it does not reshape. Anything that would require editing an existing signature is treated as a breaking change and goes through a major version.
- **Ownership is explicit.** Frames are borrowed, not owned, by consumers; `IDisposable? dataOwner` on the frame types carries ownership without naming a concrete native handle.
- **AOT compatible.** Interfaces and sealed record/enum types only — no reflection anywhere in this assembly.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the architecture as a whole.
