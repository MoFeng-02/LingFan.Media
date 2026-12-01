using System.Reflection;
using System.Runtime.InteropServices;

namespace LingFan.Media.Backends.VLCNative.Interop;

// LibVlcInstance 的 原生库发现与评分段（目录扫描/评分/核心配对/架构匹配/OS 检测）（部分类，由 LibVlcInstance.cs 按职责拆分，编译期等价）。
public sealed partial class LibVlcInstance
{
    /// <summary>返回按评分降序排列的候选清单（评分 = 架构匹配 + 含 libvlccore + 含 plugins）。</summary>
    private static List<(string Path, int Score)> LocateNativeCandidates()
    {
        var os = DetectOs();
        var roots = GetSearchRoots();
        var matches = new List<(string Path, int Score)>();

        foreach (var root in roots)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                continue;
            CollectCandidates(root, os, 0, matches);
        }

        if (matches.Count == 0)
            return matches;

        // 评分高者优先：架构匹配 > 含 libvlccore + plugins 的完整运行时 > 仅 libvlccore > 仅同名文件；
        // 同级时路径更浅优先（前置 Collect 已按 BFS 顺序，Sort 稳定保留浅层在前）。
        matches.Sort((a, b) => b.Score.CompareTo(a.Score));
        return matches;
    }

    private static void CollectCandidates(string dir, OsKind os, int depth, List<(string Path, int Score)> outMatches)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (IsLibVlcName(Path.GetFileName(file), os))
                    outMatches.Add((file, ScoreCandidate(file)));
            }
        }
        catch (UnauthorizedAccessException) { return; }
        catch (DirectoryNotFoundException) { return; }
        catch (IOException) { return; }

        if (depth >= MaxSearchDepth)
            return;

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
                CollectCandidates(sub, os, depth + 1, outMatches);
        }
        catch (UnauthorizedAccessException) { }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { }
    }

    private static int ScoreCandidate(string libPath)
    {
        var dir = Path.GetDirectoryName(libPath) ?? string.Empty;
        var os = DetectOs();
        var hasCore = false;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (IsLibVlcCoreName(Path.GetFileName(f), os))
                {
                    hasCore = true;
                    break;
                }
            }
        }
        catch (IOException) { }

        var hasPlugins = Directory.Exists(Path.Combine(dir, "plugins"));
        var score = 0;
        if (PathMatchesCurrentArch(libPath)) score += ArchMatchScore; // 关键：同架构优先，避免 x64 误加载 arm64/x86
        if (hasCore) score += 50;
        if (hasPlugins) score += 100;
        return score;
    }

    private static string? FindSiblingCore(string libPath)
    {
        var dir = Path.GetDirectoryName(libPath);
        if (dir is null)
            return null;
        var os = DetectOs();
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (IsLibVlcCoreName(Path.GetFileName(f), os))
                    return f;
            }
        }
        catch (IOException) { }
        return null;
    }

    // 当前进程架构识别（用于跨平台 RID 匹配）

    /// <summary>当前进程的架构 token：x64 / x86 / arm64 / arm（<see cref="RuntimeInformation.OSArchitecture"/>）。</summary>
    private static string ArchToken => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        Architecture.Arm => "arm",
        _ => string.Empty
    };

    /// <summary>
    /// 判断路径是否命中<b>当前进程架构</b>。规则：路径中任一段整体等于架构 token（如 <c>x64</c>），
    /// 或按 <c>-</c> 拆分后的子 token 精确等于架构 token（如 <c>win-x64</c> -> <c>x64</c>、
    /// <c>osx-arm64</c> -> <c>arm64</c>）。
    /// 用「拆分后精确匹配」而非子串包含，避免 <c>arm</c> 误中 <c>arm64</c> 之类的跨架构误判。
    /// </summary>
    private static bool PathMatchesCurrentArch(string path)
    {
        var token = ArchToken;
        if (string.IsNullOrEmpty(token))
            return false;

        foreach (var seg in path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg.Equals(token, StringComparison.OrdinalIgnoreCase))
                return true;
            foreach (var part in seg.Split('-'))
            {
                if (part.Equals(token, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private static bool IsLibVlcName(string? fileName, OsKind os)
    {
        fileName = fileName ?? string.Empty;
        return os switch
        {
            OsKind.Windows => fileName.Equals("libvlc.dll", StringComparison.OrdinalIgnoreCase),
            OsKind.Mac => fileName.Equals("libvlc.dylib", StringComparison.OrdinalIgnoreCase),
            _ => fileName.StartsWith("libvlc.so", StringComparison.OrdinalIgnoreCase) // Linux / Android：libvlc.so、libvlc.so.5 …
        };
    }

    private static bool IsLibVlcCoreName(string? fileName, OsKind os)
    {
        fileName = fileName ?? string.Empty;
        return os switch
        {
            OsKind.Windows => fileName.Equals("libvlccore.dll", StringComparison.OrdinalIgnoreCase),
            OsKind.Mac => fileName.Equals("libvlccore.dylib", StringComparison.OrdinalIgnoreCase),
            _ => fileName.StartsWith("libvlccore.so", StringComparison.OrdinalIgnoreCase)
        };
    }

    private static OsKind DetectOs()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return OsKind.Windows;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            return OsKind.Mac; // macOS + iOS 同为 .dylib
        return OsKind.Linux;   // Linux + Android 同为 .so
    }

    private static string[] GetSearchRoots()
    {
        var baseDir = AppContext.BaseDirectory;
        return new[]
        {
            baseDir,                              // 自包含发布 / 扁平布局（AppContext.BaseDirectory/libvlc.*）
            Path.Combine(baseDir, "libvlc"),     // VideoLAN.* 包原生平铺布局（libvlc/<rid>/libvlc.*）
        };
    }

    /// <summary>运行平台族（决定 libvlc 原生库文件名与发现规则）。</summary>
    private enum OsKind
    {
        /// <summary>Windows（libvlc.dll + libvlccore.dll）。</summary>
        Windows,
        /// <summary>macOS / iOS（.dylib）。</summary>
        Mac,
        /// <summary>Linux / Android（.so）。</summary>
        Linux
    }

    private static nint ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        => string.Equals(libraryName, NativeLibraryName, StringComparison.Ordinal)
            ? _nativeModule
            : IntPtr.Zero;
}
