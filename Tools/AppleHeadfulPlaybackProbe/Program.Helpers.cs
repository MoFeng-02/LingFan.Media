namespace AppleHeadfulPlaybackProbe;

internal static partial class Program
{
    private static bool HasFlag(string[] args, params string[] flags)
    {
        foreach (var a in args)
            foreach (var f in flags)
                if (string.Equals(a, f, StringComparison.OrdinalIgnoreCase))
                    return true;
        return false;
    }

    private static string? ParseOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static double ParseDouble(string[] args, string name, double fallback)
        => double.TryParse(ParseOption(args, name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static string? FindDefaultMedia()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6 && dir.Length > 0; i++)
        {
            string candidate = Path.Combine(dir, "Resources", "Video", "m1.mp4");
            if (File.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir) ?? string.Empty;
        }
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "apple-probe", "m1.mp4");
        return File.Exists(home) ? home : null;
    }
}
