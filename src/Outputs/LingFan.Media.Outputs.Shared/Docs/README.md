# LingFan.Media.Outputs.Shared

Shared audio output primitives: COM apartment helpers and PCM sample utilities used by the native audio backends.

## What it is

- `StaComWorker` — runs work on a dedicated single-threaded apartment, which is what WASAPI device and client objects require.
- `ComApartment` — apartment initialization helpers.
- `PcmS16` — signed 16-bit PCM conversion and clamping.
- `PcmGain` — gain application over a PCM buffer.

## How to use it

There is nothing to register. This is a support package; reference it when you are writing an audio backend that needs the same primitives.

```csharp
using var worker = new StaComWorker("WasapiDevice");
worker.Run(() => client.Initialize(...));

// or, from an async caller
await worker.RunAsync(() => client.Initialize(...), ct);
```

## Design notes

- **Apartment discipline is the point.** WASAPI objects created on the wrong apartment produce hangs and silent failures; centralizing the worker here keeps every backend consistent.
- **No allocation in the hot path.** The PCM helpers operate on spans.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the layer diagram.
