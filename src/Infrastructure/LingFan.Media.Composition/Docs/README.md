# LingFan.Media.Composition

The composition primitives that every `AddXxx()` registration extension hangs off: `MediaBuilder`, `MediaOptions`, and a small amount of DI plumbing.

## What it is

You normally do not call this package directly. `AddLingFanMedia()` returns a `MediaBuilder`, and each backend, renderer, and audio output package contributes an extension method on that builder. This package defines the builder and the global options those methods read and write.

- `MediaBuilder` — carries `IServiceCollection` plus `MediaOptions` through the fluent registration chain. Constructed internally so it can only come from `AddLingFanMedia()`.
- `MediaOptions` — global switches: default renderer and audio output, preferred backend, hardware decode, buffer target duration, logging, default volume.
- `AddLazySupport()` — makes `Lazy<T>` resolvable from the container, so backends can defer native initialization until a session actually opens.
- `ApplyPlatformRegistrar()` — applies a platform registration hook supplied by a shared or UI layer.

## How to use it

Nothing to register on its own — it is the return type of the entry point:

```csharp
services.AddLingFanMedia(options =>
{
    options.EnableHardwareDecode = true;
    options.BufferTargetDuration = TimeSpan.FromSeconds(3);
    options.DefaultVolume = 0.8f;
    options.PreferredBackend = "FFmpeg";   // optional backend preference
});
```

Extension packages then chain onto the returned builder:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput();
```

`AddLazySupport()` is called for you by `AddLingFanMedia()`. Call it manually only if you build the container without the entry point.

## Design notes

- **Registration is configuration, not I/O.** Every `AddXxx()` method is synchronous and touches no native library; native work happens at session open.
- **Defaults are claimed, not overwritten.** With `EnableAutoBackendSelection` on, a renderer extension sets `DefaultVideoRenderer` only when it is still null, so the first renderer you chain claims the default.
- **Defaults select among registered factories.** `DefaultVideoRenderer` and `DefaultAudioOutput` take a factory type (for example `typeof(D3D11RendererFactory)` or `typeof(WasapiOutputFactory)`). Leaving them null keeps the last registered factory in use; setting a type that is not registered logs a warning and falls back to the last registered factory. A video track without any registered renderer still leaves the video pipeline unbuilt, but the player logs a warning — register `AddHeadlessRenderer()` explicitly for headless consumption.
- **AOT compatible.** No reflection-based activation; registrations are explicit factory delegates.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the full pipeline.
