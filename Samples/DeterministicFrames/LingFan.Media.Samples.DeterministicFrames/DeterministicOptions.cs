using System.Diagnostics;
using System.Globalization;

namespace LingFan.Media.Samples.DeterministicFrames;

/// <summary>Fixed identity and formatting helpers of the deterministic frames sample.</summary>
internal static class DeterministicConstants
{
    public const string SampleId = "editing.deterministic-frames";
    public const string SampleName = "Deterministic Frames";
    public const string SampleVersion = "0.1.0";

    public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public static string FormatNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>Command-line options of the deterministic frames sample.</summary>
internal sealed class DeterministicOptions
{
    public string? Input { get; private set; }
    public int Passes { get; private set; } = 2;
    public int Warmup { get; private set; } = 1;
    public int SampleFrames { get; private set; } = 12;
    public List<double> SeekTargetsMs { get; private set; } = new() { 1000.0, 5500.0, 9750.0 };
    public string? ArtifactsRoot { get; private set; }
    public bool ShowHelp { get; private set; }

    public static DeterministicOptions Parse(string[] args)
    {
        var options = new DeterministicOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--input": options.Input = Next(args, ref i, arg); break;
                case "--passes": options.Passes = ParseInt(Next(args, ref i, arg), arg, 2); break;
                case "--warmup": options.Warmup = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--samples": options.SampleFrames = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--seek-targets": options.SeekTargetsMs = ParseTargets(Next(args, ref i, arg)); break;
                case "--out": options.ArtifactsRoot = Next(args, ref i, arg); break;
                case "--help":
                case "-h": options.ShowHelp = true; break;
                default: throw new ArgumentException($"Unknown option: {arg}");
            }
        }
        return options;
    }

    public static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.DeterministicFrames [options]");
        Console.WriteLine("  --input <path>         Input video (default: repository synthetic CC0 clip)");
        Console.WriteLine("  --passes <n>           Measured sequential passes, minimum 2 (default: 2)");
        Console.WriteLine("  --warmup <n>           Warmup passes (default: 1)");
        Console.WriteLine("  --samples <n>          Contact sheet frames, 0 disables (default: 12)");
        Console.WriteLine("  --seek-targets <list>  Comma-separated seek targets in seconds (default: 1.0,5.5,9.75)");
        Console.WriteLine("  --out <dir>            Artifacts root (default: <repo>/Samples/artifacts)");
        Console.WriteLine("  --help                 Show this help");
    }

    private static string Next(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length) throw new ArgumentException($"Missing value for {option}");
        index++;
        return args[index];
    }

    private static int ParseInt(string value, string option, int minimum)
    {
        if (!int.TryParse(value, out int parsed) || parsed < minimum)
            throw new ArgumentException($"{option} requires an integer >= {minimum}.");
        return parsed;
    }

    private static List<double> ParseTargets(string value)
    {
        var targets = new List<double>();
        foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double seconds) || !double.IsFinite(seconds) || seconds < 0)
                throw new ArgumentException($"Invalid seek target: {part}");
            targets.Add(seconds * 1000.0);
        }
        if (targets.Count == 0) throw new ArgumentException("At least one seek target is required.");
        return targets;
    }
}
