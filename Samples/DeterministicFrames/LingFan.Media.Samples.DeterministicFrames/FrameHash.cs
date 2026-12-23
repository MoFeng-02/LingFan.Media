using System.Security.Cryptography;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Samples.DeterministicFrames;

/// <summary>Metadata and pixel hash of one decoded frame in delivery order.</summary>
internal sealed record FrameMetadata(
    int Index,
    double PtsMs,
    double DurationMs,
    bool KeyFrame,
    int Width,
    int Height,
    string Format,
    int RotationDegrees,
    string Hash);

/// <summary>Hashes the decoded frame payload without changing frame ownership.</summary>
internal static class FrameHash
{
    public static bool TryCompute(VideoFrame frame, out string hash, out string? error)
    {
        hash = "";
        error = null;
        try
        {
            if (frame.Resource is SoftwareFrameResource software)
            {
                hash = Sha256(software.Data.Span);
                return true;
            }
            if (frame.Resource is IGpuTextureResource gpu)
            {
                using GpuTextureReadback readback = gpu.ReadbackToCpu();
                hash = Sha256(readback.Data.Span);
                return true;
            }
            error = "unsupported frame resource";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string Sha256(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}

/// <summary>Maps a timeline time to the frame that covers it, using reported or neighbouring PTS durations.</summary>
internal sealed class FrameTimeline
{
    private readonly double[] _starts;
    private readonly double[] _ends;

    private FrameTimeline(double[] starts, double[] ends)
    {
        _starts = starts;
        _ends = ends;
    }

    public int Count => _starts.Length;

    public double EndMs(int index) => _ends[index];

    public static FrameTimeline Build(IReadOnlyList<FrameMetadata> frames, double containerDurationMs, double fallbackFrameMs)
    {
        int n = frames.Count;
        var starts = new double[n];
        var ends = new double[n];
        for (int i = 0; i < n; i++) starts[i] = frames[i].PtsMs;
        for (int i = 0; i < n; i++)
        {
            double next = i + 1 < n ? starts[i + 1] : Math.Max(containerDurationMs, starts[i] + fallbackFrameMs);
            if (next <= starts[i]) next = starts[i] + fallbackFrameMs;
            ends[i] = next;
        }
        return new FrameTimeline(starts, ends);
    }

    public int MapTime(double ms)
    {
        int n = _starts.Length;
        if (n == 0) return -1;
        if (ms <= _starts[0]) return 0;
        for (int i = 0; i < n; i++)
            if (ms >= _starts[i] && ms < _ends[i]) return i;
        return n - 1;
    }
}
