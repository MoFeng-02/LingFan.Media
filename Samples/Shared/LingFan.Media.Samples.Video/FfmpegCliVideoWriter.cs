using System.Diagnostics;
using System.Globalization;
using System.Text;
using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Video;

/// <summary>Creates writers that pipe raw RGBA frames into an external FFmpeg CLI process.</summary>
public sealed class FfmpegCliVideoWriterFactory : IVideoWriterFactory
{
    /// <summary>Stable encoder id.</summary>
    public const string Id = "ffmpeg-cli";

    private readonly string? _executablePath;

    /// <summary>Creates the factory with an optional explicit ffmpeg executable path.</summary>
    public FfmpegCliVideoWriterFactory(string? executablePath)
    {
        _executablePath = executablePath;
    }

    /// <inheritdoc />
    public string EncoderId => Id;

    /// <inheritdoc />
    public VideoWriterCapabilities Capabilities { get; } = new(
        Id,
        "External FFmpeg CLI",
        SupportsAudioPassthrough: true,
        SupportsVideoOnly: true,
        Containers: new[] { "mp4", "webm" },
        VideoCodecs: new[] { "h264", "vp9" });

    /// <inheritdoc />
    public bool IsAvailable => !string.IsNullOrEmpty(_executablePath) && File.Exists(_executablePath);

    /// <summary>Locates the ffmpeg executable: LINGFAN_FFMPEG_EXE first, then the FFmpeg library directory.</summary>
    public static string? LocateExecutable(string? ffmpegLibraryDirectory)
    {
        string? configured = Environment.GetEnvironmentVariable("LINGFAN_FFMPEG_EXE");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return Path.GetFullPath(configured);

        if (!string.IsNullOrWhiteSpace(ffmpegLibraryDirectory))
        {
            string candidate = Path.Combine(ffmpegLibraryDirectory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <inheritdoc />
    public IVideoWriter Create(VideoWriterRequest request)
    {
        if (!IsAvailable)
            throw new InvalidOperationException("FFmpeg CLI was not found. Set LINGFAN_FFMPEG_EXE or point LINGFAN_FFMPEG_LIB_DIR at a directory containing ffmpeg.");

        string container = request.Container.ToLowerInvariant();
        string codec = request.VideoCodec.ToLowerInvariant();
        string audio = request.AudioMode.ToLowerInvariant();

        if (container == "mp4" && codec != "h264")
            throw new NotSupportedException($"FFmpeg CLI writer does not support {container} + {codec}.");
        if (container == "webm" && codec != "vp9")
            throw new NotSupportedException($"FFmpeg CLI writer does not support {container} + {codec}.");
        if (container != "mp4" && container != "webm")
            throw new NotSupportedException($"FFmpeg CLI writer does not support container {request.Container}.");
        if (audio != "video-only" && audio != "passthrough")
            throw new NotSupportedException($"Unsupported audio mode {request.AudioMode}.");
        if (audio == "passthrough")
        {
            if (string.IsNullOrWhiteSpace(request.AudioSourcePath) || !File.Exists(request.AudioSourcePath))
                throw new ArgumentException("Audio passthrough requires an existing AudioSourcePath.", nameof(request));
            if (container != "mp4")
                throw new NotSupportedException("Audio passthrough is only supported for MP4 output; use video-only for WebM.");
        }

        return new FfmpegCliVideoWriter(_executablePath!, request with { Container = container, VideoCodec = codec, AudioMode = audio });
    }
}

internal sealed class FfmpegCliVideoWriter : IVideoWriter
{
    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Task<string> _stderrTask;
    private readonly VideoWriterRequest _request;
    private bool _completed;
    private bool _disposed;

    public FfmpegCliVideoWriter(string executablePath, VideoWriterRequest request)
    {
        _request = request;
        var info = new ProcessStartInfo
        {
            FileName = executablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in BuildArguments(request))
            info.ArgumentList.Add(argument);

        _process = Process.Start(info) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        _stderrTask = _process.StandardError.ReadToEndAsync();
        _stdin = _process.StandardInput.BaseStream;
    }

    public string EncoderId => FfmpegCliVideoWriterFactory.Id;

    internal static List<string> BuildArguments(VideoWriterRequest request)
    {
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pixel_format", "rgba",
            "-video_size", $"{request.Width}x{request.Height}",
            "-framerate", FormatNumber(request.FrameRate),
            "-i", "pipe:0",
        };

        bool passthrough = request.AudioMode == "passthrough";
        if (passthrough)
        {
            args.Add("-i");
            args.Add(request.AudioSourcePath!);
        }

        args.Add("-map");
        args.Add("0:v:0");
        if (passthrough)
        {
            args.Add("-map");
            args.Add("1:a:0?");
            args.Add("-c:a");
            args.Add("copy");
        }
        else
        {
            args.Add("-an");
        }

        if (request.VideoCodec == "h264")
        {
            args.Add("-c:v");
            args.Add("libopenh264");
            args.Add("-b:v");
            args.Add($"{request.BitrateKbps}k");
            args.Add("-pix_fmt");
            args.Add("yuv420p");
        }
        else
        {
            args.Add("-c:v");
            args.Add("libvpx-vp9");
            args.Add("-b:v");
            args.Add($"{request.BitrateKbps}k");
            args.Add("-deadline");
            args.Add("realtime");
            args.Add("-cpu-used");
            args.Add("8");
            args.Add("-row-mt");
            args.Add("1");
            args.Add("-pix_fmt");
            args.Add("yuv420p");
        }

        if (request.Container == "mp4")
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }
        args.Add(request.OutputPath);
        return args;
    }

    public void WriteFrame(RgbaImage frame, TimeSpan timestamp)
    {
        if (_completed) throw new InvalidOperationException("Writer is already completed.");
        if (frame.Width != _request.Width || frame.Height != _request.Height)
            throw new ArgumentException("Frame dimensions do not match the writer request.", nameof(frame));
        try
        {
            _stdin.Write(frame.Pixels.AsSpan(0, frame.Width * frame.Height * 4));
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException($"FFmpeg input pipe closed unexpectedly: {ex.Message}", ex);
        }
    }

    public async Task CompleteAsync(CancellationToken ct = default)
    {
        if (_completed) return;
        _completed = true;
        _stdin.Dispose();
        await _process.WaitForExitAsync(ct).ConfigureAwait(false);
        string stderr = await _stderrTask.ConfigureAwait(false);
        int code = _process.ExitCode;
        if (code != 0)
            throw new InvalidOperationException($"ffmpeg exited with code {code}: {stderr.Trim()}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_completed)
            {
                try { _stdin.Dispose(); } catch (IOException) { }
                if (!_process.HasExited)
                {
                    try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                }
                try { await _process.WaitForExitAsync().ConfigureAwait(false); } catch (InvalidOperationException) { }
            }
        }
        finally
        {
            _process.Dispose();
        }
    }

    private static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
