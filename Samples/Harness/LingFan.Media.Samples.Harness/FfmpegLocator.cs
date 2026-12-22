using LingFan.Media.Samples.Bundle;

namespace LingFan.Media.Samples.Harness;

/// <summary>Locates the FFmpeg shared libraries used by the sample.</summary>
internal static class FfmpegLocator
{
    private static readonly string[] CoreComponents = { "avutil", "swresample", "swscale", "avcodec", "avformat" };

    /// <summary>
    /// Resolves the library directory: LINGFAN_FFMPEG_LIB_DIR first, then the repository ThirdParty/ffmpeg tree.
    /// </summary>
    public static string? Resolve()
    {
        string? configured = Environment.GetEnvironmentVariable("LINGFAN_FFMPEG_LIB_DIR");
        if (!string.IsNullOrWhiteSpace(configured) && HasCoreLibraries(configured))
            return Path.GetFullPath(configured);

        string? repoRoot = WorkspacePaths.FindRepoRoot();
        if (repoRoot is null) return null;

        string thirdParty = Path.Combine(repoRoot, "ThirdParty", "ffmpeg");
        if (!Directory.Exists(thirdParty)) return null;

        foreach (string dir in Directory.EnumerateDirectories(thirdParty, "*", SearchOption.AllDirectories)
                     .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (HasCoreLibraries(dir)) return dir;
        }
        return null;
    }

    private static bool HasCoreLibraries(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        try
        {
            string[] files = Directory.GetFiles(dir);
            return CoreComponents.All(component => files.Any(file => IsComponentLibrary(Path.GetFileName(file), component)));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsComponentLibrary(string fileName, string component)
    {
        if (OperatingSystem.IsWindows())
        {
            return fileName.Equals(component + ".dll", StringComparison.OrdinalIgnoreCase)
                || (fileName.StartsWith(component + "-", StringComparison.OrdinalIgnoreCase)
                    && fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        }

        if (OperatingSystem.IsMacOS())
        {
            return fileName.Equals("lib" + component + ".dylib", StringComparison.Ordinal)
                || (fileName.StartsWith("lib" + component + ".", StringComparison.Ordinal)
                    && fileName.EndsWith(".dylib", StringComparison.Ordinal));
        }

        return fileName.Equals("lib" + component + ".so", StringComparison.Ordinal)
            || fileName.StartsWith("lib" + component + ".so", StringComparison.Ordinal);
    }
}
