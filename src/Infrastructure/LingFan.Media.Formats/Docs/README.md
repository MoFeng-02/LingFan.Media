# LingFan.Media.Formats

Container format detection and demuxer plumbing shared by the backend packages.

## What it is

- `FormatDetector` — a lightweight probe that inspects the first bytes of a stream and reports the container and video codec. The fallback scheduler uses it to skip backends already known to fail on a given format before opening anything.
- `DemuxerFactory` — the base plumbing that concrete demuxer backends plug into.
- `MetadataExtractor` — reads tags and technical metadata from a stream.

This package does not demux anything itself. Actual demuxers live in `LingFan.Media.Backends.*` and `LingFan.Media.Formats.MP4`.

## How to use it

Nothing to register — `AddLingFanMedia()` registers `IFormatDetector` for you. Reach for it when you want to know what a file is before opening it:

```csharp
var detector = provider.GetRequiredService<IFormatDetector>();
var profile = await detector.DetectProfileAsync(stream);

Console.WriteLine($"{profile.Container} / {profile.Video}");
```

## Design notes

- **Probing is cheap and bounded.** Detection reads a small header window, not the whole file, so it is safe to run before committing to a backend.
- **Depends on contracts only.** Concrete demuxers are injected, never referenced.
- **AOT compatible.** No reflection; signatures are static tables.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the supported format list.
