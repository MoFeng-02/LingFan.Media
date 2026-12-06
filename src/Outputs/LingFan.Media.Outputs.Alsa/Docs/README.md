# LingFan.Media.Outputs.Alsa

The Linux ALSA audio output. Registered for completeness, but not part of the supported audio surface.

## What it is

`AddAlsaOutput()` throws `NotSupportedException` at registration time.

Linux audio is covered by `LingFan.Media.Outputs.OpenAL`, which routes to the system's configured backend and works across desktops and headless setups. A direct ALSA path would add a second, narrower device story for no benefit.

## How to use it

Use `AddOpenALOutput()` on Linux:

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddVulkanRenderer()
        .AddOpenALOutput();
```

## Design notes

- **Fail-fast, not silent.** The extension throws immediately rather than registering something that would fail later, so a mistaken registration is caught at startup.
- **Kept as a package** so the call site compiles and the intent is documented, rather than the package simply not existing.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the audio backend matrix.
