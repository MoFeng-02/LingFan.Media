namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Configuration of the simulated media server.</summary>
internal sealed class ServerOptions
{
    public required string MediaDirectory { get; init; }
    public required string JobsDirectory { get; init; }
    public required string FFmpegLibraryDirectory { get; init; }
    public string EncoderId { get; init; } = "ffmpeg-cli";
    public int MaxConcurrency { get; init; } = 3;
    public int BitrateKbps { get; init; } = 4000;
    public string ListenUrl { get; init; } = "http://127.0.0.1:0";
}
