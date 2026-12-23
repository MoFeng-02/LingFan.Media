using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.ServerSimulation;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        SimulationOptions options;
        try
        {
            options = SimulationOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Use --help for usage.");
            return 2;
        }

        if (options.ShowHelp)
        {
            SimulationOptions.PrintHelp();
            return 0;
        }

        string? repoRoot = WorkspacePaths.FindRepoRoot();
        string inputPath = options.Input ?? DefaultInputPath(repoRoot);
        if (string.IsNullOrEmpty(inputPath) || !File.Exists(inputPath))
        {
            Console.Error.WriteLine($"Input file not found: {(string.IsNullOrEmpty(inputPath) ? "(none)" : inputPath)}");
            return 2;
        }
        inputPath = Path.GetFullPath(inputPath);
        string mediaDirectory = Path.GetDirectoryName(inputPath) ?? throw new InvalidOperationException("Input path has no directory.");
        string mediaName = Path.GetFileName(inputPath);

        string? ffmpegDir = FfmpegLocator.Resolve();
        if (ffmpegDir is null)
        {
            Console.Error.WriteLine("FFmpeg native shared libraries were not found.");
            Console.Error.WriteLine("Set LINGFAN_FFMPEG_LIB_DIR to a directory containing avutil, avcodec, avformat, swscale and swresample.");
            return 2;
        }

        string configuration = ConfigurationName();
        if (options.Mode == "serve")
        {
            string artifactsRoot = WorkspacePaths.ResolveArtifactsRoot(options.ArtifactsRoot);
            string jobsDirectory = Path.Combine(artifactsRoot, "server.simulation", "work");
            Directory.CreateDirectory(jobsDirectory);
            var serverOptions = new ServerOptions
            {
                MediaDirectory = mediaDirectory,
                JobsDirectory = jobsDirectory,
                FFmpegLibraryDirectory = ffmpegDir,
                MaxConcurrency = Math.Max(2, options.Concurrency),
                ListenUrl = options.Url,
            };
            await using SimulationServer server = await SimulationServer.StartAsync(serverOptions);
            Console.WriteLine($"Listening on {server.Url} (media directory: {mediaDirectory})");
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
            try { await Task.Delay(Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { }
            return 0;
        }

        var runner = new SimulationRunner(options, ffmpegDir, mediaDirectory, inputPath, mediaName, configuration, repoRoot);
        return await runner.RunAsync();
    }

    private static string ConfigurationName()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private static string DefaultInputPath(string? repoRoot)
    {
        if (repoRoot is null) return "";
        return Path.Combine(repoRoot, "Resources", "Video", "CC", "synthetic-cc0", "avsync_counter_12s_1080p30_h264_aac.mp4");
    }
}
