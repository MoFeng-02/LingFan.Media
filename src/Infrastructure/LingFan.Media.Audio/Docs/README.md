# LingFan.Media.Audio

Audio processing that sits between the decoder and the audio output: effects, mixing, and volume.

## What it is

- `IAudioEffect` — the effect contract; `Process(AudioFrame)` in, `AudioFrame` out.
- Built-in effects — `EqualizerEffect`, `CompressorEffect`, `ReverbEffect`.
- `EffectChain` — an ordered set of effects applied per frame.
- `AudioMixer` / `MixerChannel` / `MixerSettings` — mix multiple sources down to one output.
- `VolumeControl` — gain and mute with optional ramping.
- `AudioPipelineConfig` / `AudioPipelineSetup` — declarative configuration consumed by the pipeline.
- `AudioTrack` / `AudioStats` — track description and runtime statistics.

## How to use it

Effects are attached through the builder, not registered as services:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddWasapiOutput()
        .WithAudioPipeline(new AudioPipelineConfig
        {
            Effects =
            [
                new EqualizerEffect(frequency: 1000f, gain: 3f),
                new CompressorEffect(threshold: -18f, ratio: 3f),
            ],
        });
```

Effects are stateful and can be toggled at runtime through `IAudioEffect.IsEnabled`; the configuration object you pass in is the same instance the pipeline holds.

## Design notes

- **In-place where possible.** Effects process the borrowed frame rather than allocating a new one, keeping the audio thread allocation-free.
- **Pure managed.** No native audio dependency; the output backend handles device I/O.
- **AOT compatible.** Sealed effect classes, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the pipeline overview.
