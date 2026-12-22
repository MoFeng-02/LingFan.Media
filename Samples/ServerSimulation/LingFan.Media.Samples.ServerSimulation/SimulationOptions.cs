namespace LingFan.Media.Samples.ServerSimulation;

/// <summary>Command-line options of the simulated server sample.</summary>
internal sealed class SimulationOptions
{
    public string Mode { get; private set; } = "simulate";
    public string Url { get; private set; } = "http://127.0.0.1:5080";
    public string Scenario { get; private set; } = "all";
    public int Concurrency { get; private set; } = 3;
    public double SoakSeconds { get; private set; } = 20;
    public int SampleFrames { get; private set; } = 12;
    public string? Input { get; private set; }
    public string? ArtifactsRoot { get; private set; }
    public bool ShowHelp { get; private set; }

    public static SimulationOptions Parse(string[] args)
    {
        var options = new SimulationOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--mode": options.Mode = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--url": options.Url = Next(args, ref i, arg); break;
                case "--scenario": options.Scenario = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--concurrency": options.Concurrency = ParseInt(Next(args, ref i, arg), arg, 2); break;
                case "--soak-seconds": options.SoakSeconds = ParseDouble(Next(args, ref i, arg), arg, 1); break;
                case "--samples": options.SampleFrames = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--input": options.Input = Next(args, ref i, arg); break;
                case "--out": options.ArtifactsRoot = Next(args, ref i, arg); break;
                case "--help":
                case "-h": options.ShowHelp = true; break;
                default: throw new ArgumentException($"Unknown option: {arg}");
            }
        }
        if (options.Mode != "simulate" && options.Mode != "serve")
            throw new ArgumentException("--mode must be simulate or serve.");
        return options;
    }

    public static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.ServerSimulation [options]");
        Console.WriteLine("  --mode <mode>          simulate (default): start server in-process and run scenarios");
        Console.WriteLine("                         serve: run only the HTTP server until Ctrl+C");
        Console.WriteLine("  --url <url>            Listen URL for serve mode (default: http://127.0.0.1:5080)");
        Console.WriteLine("  --scenario <name|all>  smoke, concurrency, slow-client, cancel, disconnect, soak, bad-input");
        Console.WriteLine("  --concurrency <n>      Concurrent jobs / soak batch size, minimum 2 (default: 3)");
        Console.WriteLine("  --soak-seconds <s>     Soak duration in seconds (default: 20)");
        Console.WriteLine("  --samples <n>          Contact sheet frames from the representative result (default: 12)");
        Console.WriteLine("  --input <path>         Media file exposed by the server (default: repository synthetic CC0 clip)");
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

    private static double ParseDouble(string value, string option, double minimum)
    {
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed) || parsed < minimum)
            throw new ArgumentException($"{option} requires a number >= {minimum}.");
        return parsed;
    }
}
