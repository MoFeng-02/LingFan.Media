using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Effects.Simple;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        EffectSimpleOptions options;
        try
        {
            options = EffectSimpleOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("Use --help for usage.");
            return 2;
        }

        if (options.ShowHelp)
        {
            EffectSimpleOptions.PrintHelp();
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

        string? ffmpegDir = FfmpegLocator.Resolve();
        if (ffmpegDir is null)
        {
            Console.Error.WriteLine("FFmpeg native shared libraries were not found.");
            Console.Error.WriteLine("Set LINGFAN_FFMPEG_LIB_DIR to a directory containing avutil, avcodec, avformat, swscale and swresample.");
            return 2;
        }

        string configuration = ConfigurationName();
        var bundle = new RunBundle(EffectSimpleConstants.SampleId, configuration, options.ArtifactsRoot);
        var runner = new EffectSimpleRunner(options, ffmpegDir, inputPath, configuration, bundle, repoRoot);
        RunSummary summary = await runner.RunAsync();

        Console.WriteLine($"Bundle : {bundle.RunDirectory}");
        Console.WriteLine($"Status : {summary.Status} (exit {summary.ExitCode})");
        if (!string.IsNullOrEmpty(summary.Error)) Console.WriteLine($"Error  : {summary.Error}");
        return summary.ExitCode;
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
