namespace LingFan.Media.Samples.Bundle;

/// <summary>Locates the repository root and the default artifacts directory.</summary>
public static class WorkspacePaths
{
    /// <summary>Walks up from the starting directory looking for LingFan.Media.slnx.</summary>
    public static string? FindRepoRoot(string? startDirectory = null)
    {
        DirectoryInfo? dir = new(startDirectory ?? AppContext.BaseDirectory);
        for (int i = 0; i < 14 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LingFan.Media.slnx")))
                return dir.FullName;
        }
        return null;
    }

    /// <summary>Resolves the artifacts root: explicit override, else Samples/artifacts under the repo root.</summary>
    public static string ResolveArtifactsRoot(string? overrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot))
            return Path.GetFullPath(overrideRoot);

        string? repoRoot = FindRepoRoot();
        return repoRoot is not null
            ? Path.Combine(repoRoot, "Samples", "artifacts")
            : Path.Combine(Directory.GetCurrentDirectory(), "artifacts");
    }
}
