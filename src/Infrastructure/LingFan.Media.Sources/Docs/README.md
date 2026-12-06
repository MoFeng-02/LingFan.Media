# LingFan.Media.Sources

Media sources and streams — local files, memory streams, and network URLs, including the security guards around remote input.

## What it is

- `FileMediaSource` / `FileMediaStream` — local file access.
- `StreamMediaSource` / `PassThroughMediaStream` — wrap a `Stream` you already own.
- `NetworkMediaSource` / `NetworkMediaStream` — HTTP(S) playback with range requests and seeking.
- `MediaStreamFactory` — resolves a source into a stream.
- `SsrfGuard` / `SsrfConnectGuard` — server-side request forgery protection, including DNS pinning so a validated host cannot be re-resolved to a private address between check and connect.

## How to use it

Nothing to register — `AddLingFanMedia()` wires these up. You construct a source and pass it to the player:

```csharp
await player.OpenAsync(new FileMediaSource("movie.mp4"));

// or
await player.OpenAsync(new StreamMediaSource(myStream, "my-stream", ownsStream: false));

// or
await player.OpenAsync(new NetworkMediaSource("https://example.com/video.mp4"));
```

The network sources honour `Accept-Ranges` and support mid-playback seeking; the connection is made through a named `HttpClient` that pins the resolved address.

## Design notes

- **SSRF protection is on by default.** Remote sources validate the target and pin DNS before connecting. Relaxed certificate validation is available but must be requested explicitly per source, and it still goes through the SSRF guard.
- **Ownership is explicit.** Whether a wrapped stream is disposed with the source is a constructor argument, not an assumption.
- **AOT compatible.** No reflection.

See the [main README](https://github.com/MoFeng-02/LingFan.Media#readme) for the validated source matrix.
