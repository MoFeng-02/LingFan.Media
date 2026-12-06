# LingFan.Media.Outputs.OpenAL

The portable audio output, built on OpenAL. Works on Windows, Linux, macOS, and Android — the one audio backend you can register unconditionally.

## What it is

`AddOpenALOutput()` registers an `IAudioOutputFactory` that streams `AudioFrame` PCM into an OpenAL source. It handles device enumeration, format negotiation, and underrun recovery.

This is the audio path to reach for when you want one registration that works everywhere, or when the platform-native backend is not available.

## How to use it

```csharp
services.AddLingFanMedia()
        .AddFFmpeg()
        .AddOpenGLRenderer()
        .AddOpenALOutput();
```

For a cross-platform app, prefer it as the default and only swap to a native backend where you specifically want lower latency:

```csharp
var builder = services.AddLingFanMedia().AddFFmpeg();

if (OperatingSystem.IsWindows())
{
    builder.AddWasapiOutput();
}
else
{
    builder.AddOpenALOutput();
}
```

## Design notes

- **No platform guard.** Unlike the native backends, registration succeeds everywhere; a missing native OpenAL library surfaces as a runtime error when a session opens, not at registration.
- **PCM in, nothing else.** The output consumes `AudioFrame` and does no decoding or resampling beyond what OpenAL itself provides.
- **AOT compatible.** `[LibraryImport]`, no reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the audio backend matrix.
