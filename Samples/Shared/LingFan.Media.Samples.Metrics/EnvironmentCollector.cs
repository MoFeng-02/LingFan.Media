using System.Globalization;
using System.Runtime.InteropServices;

namespace LingFan.Media.Samples.Metrics;

/// <summary>Collects environment information without native dependencies.</summary>
public static class EnvironmentCollector
{
    /// <summary>Collects runtime and machine information for the manifest.</summary>
    public static RuntimeInfo CollectRuntime()
    {
        return new RuntimeInfo
        {
            DotnetVersion = Environment.Version.ToString(),
            Os = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" : OperatingSystem.IsMacOS() ? "macOS" : "Other",
            OsVersion = RuntimeInformation.OSDescription,
            Arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            CpuModel = ReadCpuModel(),
            LogicalCores = Environment.ProcessorCount,
            TotalMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            Gpus = new List<GpuInfo>(),
        };
    }

    /// <summary>Collects build configuration and optional revision information.</summary>
    public static BuildInfo CollectBuild(string configuration, string? commit = null)
    {
        return new BuildInfo
        {
            Configuration = configuration,
            Commit = commit ?? Environment.GetEnvironmentVariable("LINGFAN_SAMPLE_COMMIT"),
            Dirty = null,
        };
    }

    private static string? ReadCpuModel()
    {
        try
        {
            if (OperatingSystem.IsLinux() && File.Exists("/proc/cpuinfo"))
            {
                foreach (string line in File.ReadLines("/proc/cpuinfo"))
                {
                    if (!line.StartsWith("model name", StringComparison.OrdinalIgnoreCase)) continue;
                    int colon = line.IndexOf(':');
                    if (colon >= 0)
                    {
                        string model = line[(colon + 1)..].Trim();
                        if (model.Length > 0) return model;
                    }
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                string? identifier = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER");
                if (!string.IsNullOrWhiteSpace(identifier)) return identifier.Trim();
            }
        }
        catch (IOException)
        {
            // Best-effort field: leave null when the platform source is unreadable.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort field: leave null when the platform source is unreadable.
        }
        return null;
    }
}

/// <summary>Formats numbers with invariant culture for CSV output.</summary>
internal static class InvariantFormat
{
    public static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    public static string Integer(long value) => value.ToString(CultureInfo.InvariantCulture);
}
