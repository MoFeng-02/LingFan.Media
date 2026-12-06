# LingFan.Media.Video

Video processing that sits between the decoder and the renderer: scaling, color conversion, deinterlacing, and frame-rate conversion.

## What it is

- `IVideoProcessor` — the processor contract.
- Built-in processors — `ScalingProcessor`, `ColorSpaceConverter`, `Deinterlacer`, `FrameRateConverter`.
- `VideoProcessor` — applies a configured processor chain to a frame.
- `VideoPipelineConfig` / `VideoPipelineSetup` — declarative configuration for the video path.
- `VideoTrack` / `VideoStats` — track description and runtime statistics.
- `DeinterlaceMode` / `ScalingAlgorithm` — the neutral option enums.

## How to use it

Processors are attached through the builder:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddD3D11Renderer()
        .AddWasapiOutput()
        .WithVideoPipeline(new VideoPipelineConfig
        {
            TargetWidth = 1280,
            TargetHeight = 720,
            AspectRatio = AspectRatioMode.Uniform,
            Processors = [new Deinterlacer(DeinterlaceMode.Blend)],
        });
```

## Design notes

- **CPU-side by default.** These processors operate on frames the pipeline already holds; GPU-side scaling and conversion belong to the renderer and happen without a round trip to system memory.
- **Borrowed frames.** A processor returns a frame valid for the current callback only — clone it if you need to retain it.
- **AOT compatible.** Sealed processors, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the pipeline overview.
