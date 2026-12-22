namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Command-line options of the simple effect sample.</summary>
internal sealed class EffectSimpleOptions
{
    public string? Input { get; private set; }
    public string Encoder { get; private set; } = "ffmpeg-cli";
    public string Container { get; private set; } = "mp4";
    public string VideoCodec { get; private set; } = "h264";
    public string AudioMode { get; private set; } = "video-only";
    public string Accel { get; private set; } = "cpu";
    public double Brightness { get; private set; } = 0.08;
    public double Contrast { get; private set; } = 1.15;
    public double Saturation { get; private set; } = 0.85;
    public int BitrateKbps { get; private set; } = 4000;
    public int Runs { get; private set; } = 5;
    public int Warmup { get; private set; } = 1;
    public int SampleFrames { get; private set; } = 12;
    public string? ArtifactsRoot { get; private set; }
    public bool ShowHelp { get; private set; }

    public static EffectSimpleOptions Parse(string[] args)
    {
        var options = new EffectSimpleOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--input": options.Input = Next(args, ref i, arg); break;
                case "--encoder": options.Encoder = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--container": options.Container = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--codec": options.VideoCodec = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--audio": options.AudioMode = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--accel": options.Accel = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--brightness": options.Brightness = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--contrast": options.Contrast = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--saturation": options.Saturation = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--bitrate": options.BitrateKbps = ParseInt(Next(args, ref i, arg), arg, 1); break;
                case "--runs": options.Runs = ParseInt(Next(args, ref i, arg), arg, 1); break;
                case "--warmup": options.Warmup = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--samples": options.SampleFrames = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--out": options.ArtifactsRoot = Next(args, ref i, arg); break;
                case "--help":
                case "-h": options.ShowHelp = true; break;
                default: throw new ArgumentException($"Unknown option: {arg}");
            }
        }
        if (options.AudioMode != "video-only" && options.AudioMode != "passthrough")
            throw new ArgumentException("--audio must be video-only or passthrough.");
        if (options.Accel != "cpu" && options.Accel != "gpu")
            throw new ArgumentException("--accel must be cpu or gpu.");
        return options;
    }

    public static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.Effects.Simple [options]");
        Console.WriteLine("  --input <path>       Input video (default: repository synthetic CC0 clip)");
        Console.WriteLine("  --encoder <id>       ffmpeg-cli (default) or media-foundation");
        Console.WriteLine("  --container <name>   mp4 (default) or webm");
        Console.WriteLine("  --codec <name>       h264 (default) or vp9");
        Console.WriteLine("  --audio <mode>       video-only (default) or passthrough (ffmpeg-cli + mp4)");
        Console.WriteLine("  --accel <mode>       cpu (default) or gpu (D3D11 hardware decode + library GPU stage, CPU fallback)");
        Console.WriteLine("  --brightness <v>     Normalized brightness offset (default: 0.08)");
        Console.WriteLine("  --contrast <v>       Contrast multiplier around mid-grey (default: 1.15)");
        Console.WriteLine("  --saturation <v>     Saturation multiplier (default: 0.85)");
        Console.WriteLine("  --bitrate <kbps>     Target video bitrate (default: 4000)");
        Console.WriteLine("  --runs <n>           Measured runs (default: 5)");
        Console.WriteLine("  --warmup <n>         Warmup runs (default: 1)");
        Console.WriteLine("  --samples <n>        Contact sheet frame pairs, 0 disables (default: 12)");
        Console.WriteLine("  --out <dir>          Artifacts root (default: <repo>/Samples/artifacts)");
        Console.WriteLine("  --help               Show this help");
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

    private static double ParseDouble(string value, string option)
    {
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed))
            throw new ArgumentException($"{option} requires a finite number.");
        return parsed;
    }
}
