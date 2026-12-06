# LingFan.Media.Outputs.AppleAudioUnit

The low-level Apple audio engine. An AudioUnit wrapper that `CoreAudio` and `AvAudioEngine` are both built on.

## What it is

`AudioUnitEngine` is a sealed class that owns an `AudioUnit`, accepts `AudioFrame` PCM through `Submit`, and exposes playback position, latency, and volume. It is the shared implementation behind the two public Apple audio outputs.

```csharp
public sealed unsafe partial class AudioUnitEngine : IDisposable
{
    public AudioUnitEngine(uint componentSubType, string displayName);

    public void MarkReady();
    public void Initialize(int sampleRate, int channels);
    public void Pause();
    public void Resume();
    public void Flush();
    public double GetPlaybackPosition();
    public TimeSpan Latency { get; }
    public float Volume { get; set; }
    public void Submit(AudioFrame frame);
    public void Dispose();
}
```

The two component subtypes it knows about:

| Constant | Value | Used by |
| --- | --- | --- |
| `SubTypeDefaultOutput` | `0x64656620` | `LingFan.Media.Outputs.CoreAudio` (macOS) |
| `SubTypeRemoteIO` | `0x72696F63` | `LingFan.Media.Outputs.AvAudioEngine` (iOS) |

## How to use it

**You normally do not register this package.** It has no DI extension by design — it is an implementation detail shared by the two Apple audio outputs. Register `AddCoreAudioOutput()` or `AddAvAudioEngineOutput()` instead.

Use it directly only if you are writing your own Apple audio path:

```csharp
using var engine = new AudioUnitEngine(AudioUnitEngine.SubTypeDefaultOutput, "Main Output");
engine.Initialize(48000, 2);
engine.Submit(frame);
```

## Design notes

- **Deliberately not registered.** Registering it directly would create a second engine alongside the one the output factory owns.
- **Apple support is on hold.** The implementation exists but has not been validated on real hardware.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the platform status table.
