namespace LingFan.Media.Samples.Harness;

/// <summary>Fixed identity of the headless harness sample.</summary>
internal static class HarnessConstants
{
    public const string SampleId = "harness.headless";
    public const string SampleName = "Headless Harness";
    public const string SampleVersion = "0.1.0";
}

/// <summary>Command-line options of the headless harness.</summary>
internal sealed class HarnessOptions
{
    /// <summary>Input video path; defaults to the repository synthetic CC0 clip.</summary>
    public string? Input { get; private set; }

    /// <summary>Number of measured runs; defaults to 5.</summary>
    public int Runs { get; private set; } = 5;

    /// <summary>Number of warmup runs; defaults to 1.</summary>
    public int Warmup { get; private set; } = 1;

    /// <summary>Number of frames sampled for the contact sheet; 0 disables sampling.</summary>
    public int SampleFrames { get; private set; } = 12;

    /// <summary>Override for the artifacts root directory.</summary>
    public string? ArtifactsRoot { get; private set; }

    /// <summary>Whether help was requested.</summary>
    public bool ShowHelp { get; private set; }

    /// <summary>Parses command-line arguments.</summary>
    public static HarnessOptions Parse(string[] args)
    {
        var options = new HarnessOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--input":
                    options.Input = NextValue(args, ref i, arg);
                    break;
                case "--runs":
                    options.Runs = ParseInt(NextValue(args, ref i, arg), arg, 1);
                    break;
                case "--warmup":
                    options.Warmup = ParseInt(NextValue(args, ref i, arg), arg, 0);
                    break;
                case "--samples":
                    options.SampleFrames = ParseInt(NextValue(args, ref i, arg), arg, 0);
                    break;
                case "--out":
                    options.ArtifactsRoot = NextValue(args, ref i, arg);
                    break;
                case "--help":
                case "-h":
                    options.ShowHelp = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown option: {arg}");
            }
        }
        return options;
    }

    /// <summary>Prints usage text.</summary>
    public static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.Harness [options]");
        Console.WriteLine("  --input <path>     Input video (default: repository synthetic CC0 clip)");
        Console.WriteLine("  --runs <n>         Measured runs (default: 5)");
        Console.WriteLine("  --warmup <n>       Warmup runs (default: 1)");
        Console.WriteLine("  --samples <n>      Frames sampled for the contact sheet, 0 disables (default: 12)");
        Console.WriteLine("  --out <dir>        Artifacts root (default: <repo>/Samples/artifacts)");
        Console.WriteLine("  --help             Show this help");
    }

    private static string NextValue(string[] args, ref int index, string option)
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
}
