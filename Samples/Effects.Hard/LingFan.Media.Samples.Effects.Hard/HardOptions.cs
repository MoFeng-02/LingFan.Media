namespace LingFan.Media.Samples.Effects.Hard;

/// <summary>Command-line options of the motion-compensated interpolation sample.</summary>
internal sealed class HardOptions
{
    public string? Input { get; private set; }
    public string Encoder { get; private set; } = "ffmpeg-cli";
    public string Container { get; private set; } = "mp4";
    public string VideoCodec { get; private set; } = "h264";
    public string AudioMode { get; private set; } = "video-only";
    public int BitrateKbps { get; private set; } = 4000;
    public int FlowScale { get; private set; } = 8;
    public int FlowBlock { get; private set; } = 8;
    public int FlowSearch { get; private set; } = 6;
    public int Runs { get; private set; } = 2;
    public int Warmup { get; private set; } = 1;
    public int SampleFrames { get; private set; } = 6;
    public string? ArtifactsRoot { get; private set; }
    public bool ShowHelp { get; private set; }

    public static HardOptions Parse(string[] args)
    {
        var options = new HardOptions();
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
                case "--bitrate": options.BitrateKbps = ParseInt(Next(args, ref i, arg), arg, 1); break;
                case "--flow-scale": options.FlowScale = ParseInt(Next(args, ref i, arg), arg, 1); break;
                case "--flow-block": options.FlowBlock = ParseInt(Next(args, ref i, arg), arg, 2); break;
                case "--flow-search": options.FlowSearch = ParseInt(Next(args, ref i, arg), arg, 0); break;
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
        return options;
    }

    public static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.Effects.Hard [options]");
        Console.WriteLine("  --input <path>        Input video (default: repository synthetic CC0 clip)");
        Console.WriteLine("  --encoder <id>        ffmpeg-cli (default) or media-foundation");
        Console.WriteLine("  --container <name>    mp4 (default) or webm");
        Console.WriteLine("  --codec <name>        h264 (default) or vp9");
        Console.WriteLine("  --audio <mode>        video-only (default) or passthrough (ffmpeg-cli + mp4)");
        Console.WriteLine("  --bitrate <kbps>      Target video bitrate (default: 4000)");
        Console.WriteLine("  --flow-scale <n>      Motion grid reduction factor (default: 8)");
        Console.WriteLine("  --flow-block <n>      Block edge in motion-grid pixels (default: 8)");
        Console.WriteLine("  --flow-search <n>     Search radius in motion-grid pixels (default: 6)");
        Console.WriteLine("  --runs <n>            Measured runs (default: 2)");
        Console.WriteLine("  --warmup <n>          Warmup runs (default: 1)");
        Console.WriteLine("  --samples <n>         Contact sheet input/interpolated pairs, 0 disables (default: 6)");
        Console.WriteLine("  --out <dir>           Artifacts root (default: <repo>/Samples/artifacts)");
        Console.WriteLine("  --help                Show this help");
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
}
