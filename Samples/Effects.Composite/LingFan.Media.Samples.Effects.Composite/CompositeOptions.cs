namespace LingFan.Media.Samples.Effects.Composite;

/// <summary>Command-line options of the composite effect sample.</summary>
internal sealed class CompositeOptions
{
    public string? Input { get; private set; }
    public string? Foreground { get; private set; }
    public string Encoder { get; private set; } = "ffmpeg-cli";
    public string Container { get; private set; } = "mp4";
    public string VideoCodec { get; private set; } = "h264";
    public string AudioMode { get; private set; } = "video-only";
    public double Brightness { get; private set; } = 0.05;
    public double Contrast { get; private set; } = 1.1;
    public double Saturation { get; private set; } = 0.9;
    public int BlurRadius { get; private set; } = 4;
    public double VignetteStrength { get; private set; } = 0.35;
    public double VignetteStart { get; private set; } = 0.5;
    public int PipWidth { get; private set; } = 384;
    public int Margin { get; private set; } = 40;
    public string Watermark { get; private set; } = "LINGFAN";
    public int BitrateKbps { get; private set; } = 4000;
    public int Runs { get; private set; } = 5;
    public int Warmup { get; private set; } = 1;
    public int SampleFrames { get; private set; } = 12;
    public string? ArtifactsRoot { get; private set; }
    public bool ShowHelp { get; private set; }

    public static CompositeOptions Parse(string[] args)
    {
        var options = new CompositeOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--input": options.Input = Next(args, ref i, arg); break;
                case "--foreground": options.Foreground = Next(args, ref i, arg); break;
                case "--encoder": options.Encoder = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--container": options.Container = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--codec": options.VideoCodec = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--audio": options.AudioMode = Next(args, ref i, arg).ToLowerInvariant(); break;
                case "--brightness": options.Brightness = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--contrast": options.Contrast = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--saturation": options.Saturation = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--blur": options.BlurRadius = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--vignette": options.VignetteStrength = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--vignette-start": options.VignetteStart = ParseDouble(Next(args, ref i, arg), arg); break;
                case "--pip-width": options.PipWidth = ParseInt(Next(args, ref i, arg), arg, 16); break;
                case "--margin": options.Margin = ParseInt(Next(args, ref i, arg), arg, 0); break;
                case "--watermark": options.Watermark = Next(args, ref i, arg); break;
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
        if (options.VignetteStrength < 0 || options.VignetteStrength > 1)
            throw new ArgumentException("--vignette must be within 0..1.");
        if (options.VignetteStart < 0 || options.VignetteStart >= 1)
            throw new ArgumentException("--vignette-start must be within 0..1 (exclusive of 1).");
        return options;
    }

    public static void PrintHelp()
    {
        Console.WriteLine("Usage: LingFan.Media.Samples.Effects.Composite [options]");
        Console.WriteLine("  --input <path>       Main input video (default: repository synthetic CC0 clip)");
        Console.WriteLine("  --foreground <path>  Second input decoded for the picture-in-picture inset (default: same as --input)");
        Console.WriteLine("  --encoder <id>       ffmpeg-cli (default) or media-foundation");
        Console.WriteLine("  --container <name>   mp4 (default) or webm");
        Console.WriteLine("  --codec <name>       h264 (default) or vp9");
        Console.WriteLine("  --audio <mode>       video-only (default) or passthrough (ffmpeg-cli + mp4)");
        Console.WriteLine("  --brightness <v>     Normalized brightness offset (default: 0.05)");
        Console.WriteLine("  --contrast <v>       Contrast multiplier around mid-grey (default: 1.1)");
        Console.WriteLine("  --saturation <v>     Saturation multiplier (default: 0.9)");
        Console.WriteLine("  --blur <radius>      Box blur radius in pixels, 0 disables (default: 4)");
        Console.WriteLine("  --vignette <v>       Vignette strength at corners 0..1 (default: 0.35)");
        Console.WriteLine("  --vignette-start <v> Normalized radius where the vignette starts (default: 0.5)");
        Console.WriteLine("  --pip-width <px>     Foreground inset width in pixels (default: 384)");
        Console.WriteLine("  --margin <px>        Inset and watermark distance from canvas edges (default: 40)");
        Console.WriteLine("  --watermark <text>   Watermark badge text, empty disables (default: LINGFAN)");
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
