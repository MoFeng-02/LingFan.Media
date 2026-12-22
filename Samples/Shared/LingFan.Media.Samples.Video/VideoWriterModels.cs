using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Video;

/// <summary>Description of one video output request.</summary>
public sealed record VideoWriterRequest
{
    /// <summary>Absolute or relative output file path.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Frame width in pixels; must be even for encoders that consume NV12.</summary>
    public required int Width { get; init; }

    /// <summary>Frame height in pixels; must be even for encoders that consume NV12.</summary>
    public required int Height { get; init; }

    /// <summary>Output frame rate in frames per second.</summary>
    public required double FrameRate { get; init; }

    /// <summary>Container id: "mp4" or "webm".</summary>
    public required string Container { get; init; }

    /// <summary>Video codec id: "h264" or "vp9".</summary>
    public required string VideoCodec { get; init; }

    /// <summary>Audio mode: "video-only" or "passthrough".</summary>
    public required string AudioMode { get; init; }

    /// <summary>Original media path used for audio passthrough; required when AudioMode is "passthrough".</summary>
    public string? AudioSourcePath { get; init; }

    /// <summary>Target video bitrate in kbit/s.</summary>
    public int BitrateKbps { get; init; } = 4000;
}

/// <summary>Self-reported capabilities of one video writer implementation.</summary>
public sealed record VideoWriterCapabilities(
    string EncoderId,
    string DisplayName,
    bool SupportsAudioPassthrough,
    bool SupportsVideoOnly,
    IReadOnlyList<string> Containers,
    IReadOnlyList<string> VideoCodecs);

/// <summary>Accepts RGBA32 frames in presentation order and produces one encoded video file.</summary>
public interface IVideoWriter : IAsyncDisposable
{
    /// <summary>Encoder id that created this writer.</summary>
    string EncoderId { get; }

    /// <summary>Appends one RGBA32 frame. Frames are written at the requested constant frame rate.</summary>
    void WriteFrame(RgbaImage frame, TimeSpan timestamp);

    /// <summary>Finalizes the container and waits for the encoder to exit.</summary>
    Task CompleteAsync(CancellationToken ct = default);
}

/// <summary>Creates video writers for one encoder backend.</summary>
public interface IVideoWriterFactory
{
    /// <summary>Stable encoder id.</summary>
    string EncoderId { get; }

    /// <summary>Capabilities reported by this backend.</summary>
    VideoWriterCapabilities Capabilities { get; }

    /// <summary>Whether this backend can be used on the current machine.</summary>
    bool IsAvailable { get; }

    /// <summary>Creates a writer; throws NotSupportedException when the request exceeds the capabilities.</summary>
    IVideoWriter Create(VideoWriterRequest request);
}

/// <summary>Lists the video writer backends known to the samples.</summary>
public static class VideoWriterCatalog
{
    /// <summary>Creates the default backend list for the given FFmpeg library directory.</summary>
    public static IReadOnlyList<IVideoWriterFactory> CreateDefault(string? ffmpegLibraryDirectory)
    {
        return new IVideoWriterFactory[]
        {
            new FfmpegCliVideoWriterFactory(FfmpegCliVideoWriterFactory.LocateExecutable(ffmpegLibraryDirectory)),
            new MediaFoundationVideoWriterFactory(),
        };
    }

    /// <summary>Finds a backend by encoder id; returns null when unknown.</summary>
    public static IVideoWriterFactory? Find(IReadOnlyList<IVideoWriterFactory> factories, string encoderId)
    {
        return factories.FirstOrDefault(factory => string.Equals(factory.EncoderId, encoderId, StringComparison.OrdinalIgnoreCase));
    }
}
