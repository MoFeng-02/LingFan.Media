namespace LingFan.Media.Backends.FFmpeg.Integration.Tests;

/// <summary>
/// 原生集成测试环境：定位 FFmpeg 共享库目录与入库 CC0 样本。
/// </summary>
/// <remarks>
/// <para>FFmpeg 共享库不入库。CI 在测试前下载 LGPL shared 构建并把目录写入
/// <see cref="LibraryDirectoryVariable"/>；本地未设置时回退查找仓库 ThirdParty/ffmpeg 下的构建。</para>
/// <para>找不到时：CI 已置 <see cref="RequiredVariable"/> 为 1 则直接失败（不允许静默跳过），
/// 本地默认跳过。</para>
/// </remarks>
internal static class NativeTestEnvironment
{
    /// <summary>指向 FFmpeg 共享库目录的环境变量名。</summary>
    public const string LibraryDirectoryVariable = "LINGFAN_FFMPEG_LIB_DIR";

    /// <summary>置 1 表示原生库缺席时测试必须失败而不是跳过。</summary>
    public const string RequiredVariable = "LINGFAN_FFMPEG_REQUIRED";

    /// <summary>FFmpeg 加载器要求的核心组件（与后端加载器的组件清单一致）。</summary>
    private static readonly string[] CoreComponents = { "avutil", "swresample", "swscale", "avcodec", "avformat" };

    private static readonly Lazy<string?> LibraryDirectoryLazy =
        new(LocateLibraryDirectory, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>入库 CC0 样本所在目录（构建时复制到输出目录）。</summary>
    public static string AssetsDirectory => Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>定位 FFmpeg 共享库目录；缺席时按环境决定跳过或失败。</summary>
    /// <returns>含 FFmpeg 共享库的目录绝对路径。</returns>
    public static string RequireLibraryDirectory()
    {
        if (LibraryDirectoryLazy.Value is { } dir)
            return dir;

        const string reason =
            "未找到 FFmpeg 原生共享库。请把 LINGFAN_FFMPEG_LIB_DIR 指向含 avutil/avcodec/avformat/swscale/swresample 的目录" +
            "（CI 会自动下载 LGPL shared 构建）。";
        if (string.Equals(Environment.GetEnvironmentVariable(RequiredVariable), "1", StringComparison.Ordinal))
            throw new InvalidOperationException(reason);
        Assert.Skip(reason);
        return string.Empty;
    }

    /// <summary>取入库样本的绝对路径；文件缺席直接失败。</summary>
    /// <param name="fileName">样本文件名（不含目录）。</param>
    /// <returns>样本绝对路径。</returns>
    public static string AssetPath(string fileName)
    {
        string path = Path.Combine(AssetsDirectory, fileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"入库测试样本缺失：{fileName}", path);
        return path;
    }

    private static string? LocateLibraryDirectory()
    {
        string? configured = Environment.GetEnvironmentVariable(LibraryDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
            return HasCoreLibraries(configured) ? Path.GetFullPath(configured) : null;

        // 本地便利：仓库 ThirdParty/ffmpeg 下按平台命名查找（该目录被 git 忽略，不入库）。
        string? repoRoot = FindRepositoryRoot();
        if (repoRoot is null)
            return null;
        string thirdParty = Path.Combine(repoRoot, "ThirdParty", "ffmpeg");
        if (!Directory.Exists(thirdParty))
            return null;

        foreach (string dir in Directory.EnumerateDirectories(thirdParty, "*", SearchOption.AllDirectories)
                     .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (HasCoreLibraries(dir))
                return dir;
        }
        return null;
    }

    private static string? FindRepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        for (int depth = 0; depth < 12 && dir is not null; depth++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LingFan.Media.slnx")))
                return dir.FullName;
        }
        return null;
    }

    private static bool HasCoreLibraries(string dir)
    {
        if (!Directory.Exists(dir))
            return false;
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
            return fileName.Equals($"{component}.dll", StringComparison.OrdinalIgnoreCase)
                || (fileName.StartsWith(component + "-", StringComparison.OrdinalIgnoreCase)
                    && fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

        if (OperatingSystem.IsMacOS())
            return fileName.Equals($"lib{component}.dylib", StringComparison.Ordinal)
                || (fileName.StartsWith($"lib{component}.", StringComparison.Ordinal)
                    && fileName.EndsWith(".dylib", StringComparison.Ordinal));

        return fileName.Equals($"lib{component}.so", StringComparison.Ordinal)
            || fileName.StartsWith($"lib{component}.so.", StringComparison.Ordinal);
    }
}
