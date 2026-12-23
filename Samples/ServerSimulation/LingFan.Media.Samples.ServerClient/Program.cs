namespace LingFan.Media.Samples.ServerClient;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        string? server = null;
        string scenario = ScenarioNames.Smoke;
        int concurrency = 3;
        double soakSeconds = 20;
        string media = "avsync_counter_12s_1080p30_h264_aac.mp4";
        string? outputDirectory = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--server": server = Next(args, ref i, arg); break;
                case "--scenario": scenario = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--concurrency": concurrency = ParseInt(Next(args, ref i, arg), arg, 2); break;
                case "--soak-seconds": soakSeconds = ParseDouble(Next(args, ref i, arg), arg, 1); break;
                case "--media": media = Next(args, ref i, arg); break;
                case "--output": outputDirectory = Next(args, ref i, arg); break;
                case "--help":
                case "-h": PrintHelp(); return 0;
                default: Console.Error.WriteLine($"Unknown option: {arg}"); return 2;
            }
        }

        if (string.IsNullOrWhiteSpace(server))
        {
            Console.Error.WriteLine("--server <url> is required.");
            PrintHelp();
            return 2;
        }

        string[] scenarios = scenario == "all"
            ? ScenarioNames.All
            : scenario.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var client = new SimulatedClient(new ClientScenarioOptions
        {
            BaseAddress = server,
            MediaName = media,
            Concurrency = concurrency,
            SoakSeconds = soakSeconds,
            OutputDirectory = outputDirectory,
        });

        int exitCode = 0;
        foreach (string name in scenarios)
        {
            ScenarioResult result = await client.RunAsync(name);
            bool passed = result.Checks.All(check => check.Passed);
            Console.WriteLine($"== scenario {name}: {(passed ? "passed" : "failed")} wall={result.WallMs:F0}ms jobs={result.Jobs.Count}");
            foreach (ScenarioCheck check in result.Checks)
                Console.WriteLine($"  [{(check.Passed ? "x" : " ")}] {check.Id}: {check.Detail}");
            if (!passed) exitCode = 1;
        }
        return exitCode;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.ServerClient --server <url> [options]");
        Console.WriteLine("  --scenario <name|all>   smoke, concurrency, slow-client, cancel, disconnect, soak, bad-input (default: smoke)");
        Console.WriteLine("  --concurrency <n>       Concurrent jobs / soak batch size, minimum 2 (default: 3)");
        Console.WriteLine("  --soak-seconds <s>      Soak duration in seconds (default: 20)");
        Console.WriteLine("  --media <name>          Media file name on the server");
        Console.WriteLine("  --output <dir>          Directory for downloaded result videos");
        Console.WriteLine("  --help                  Show this help");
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
