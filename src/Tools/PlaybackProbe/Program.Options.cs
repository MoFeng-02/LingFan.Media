namespace PlaybackProbe;

/// <summary>
/// 命令行开关的解析结果。
/// </summary>
/// <remarks>
/// <para>解析与使用分开，是为了让「哪些开关互斥」这类判定集中在一处：
/// 互斥关系写在 <see cref="TryParse"/> 里，后续任何一段代码都不必再自己复核。</para>
/// </remarks>
internal sealed class ProbeOptions
{
    /// <summary>媒体文件路径。</summary>
    public required string File { get; init; }

    /// <summary>播放时长（秒）。</summary>
    public required double Seconds { get; init; }

    /// <summary>使用真实 WASAPI 出声。</summary>
    public bool UseSound { get; init; }

    /// <summary>使用 D3D11 渲染器（默认无头 NoOp）。</summary>
    public bool UseGpu { get; init; }

    /// <summary>同一源开两次，演示缓存命中。</summary>
    public bool Repeat { get; init; }

    /// <summary>输出调试级日志。</summary>
    public bool Verbose { get; init; }

    /// <summary>关闭 SourceReader 解码一体，强制走自管 MFT。</summary>
    public bool NoFusion { get; init; }

    /// <summary>无头批量处理：关同步与实时节流。</summary>
    public bool Fastest { get; init; }

    /// <summary>无头帧消费：对每帧算平均亮度。</summary>
    public bool Analyze { get; init; }

    /// <summary>GPU 帧拷贝验收。</summary>
    public bool GpuCopy { get; init; }

    /// <summary>GPU 帧出口验收。</summary>
    public bool GpuExport { get; init; }

    /// <summary>GPU 帧所有权验收（Retain/Clone 跨回调零拷贝持有）。</summary>
    public bool GpuRetain { get; init; }

    /// <summary>只装配视频路（不注册音频解码/输出）。</summary>
    public bool VideoOnly { get; init; }

    /// <summary>只装配音频路（不注册视频解码/渲染）。</summary>
    public bool AudioOnly { get; init; }

    /// <summary>
    /// 解析命令行。互斥开关冲突时打印原因并给出退出码。
    /// </summary>
    /// <param name="args">命令行参数。</param>
    /// <param name="options">解析结果。</param>
    /// <param name="exitCode">冲突时的退出码（成功时为 0）。</param>
    /// <returns>解析成功返回 <see langword="true"/>。</returns>
    public static bool TryParse(string[] args, out ProbeOptions options, out int exitCode)
    {
        exitCode = 0;
        string file = ParseOption(args, "--file") ?? "Resources/Video/m1.mp4";
        bool videoOnly = args.Contains("--video-only");
        bool audioOnly = args.Contains("--audio-only");

        // 双缺席等于没有任何解码能力，装配必然失败；在解析阶段就拒绝，
        // 比让它走到管线里再抛一个「找不到解码器」要容易定位。
        if (videoOnly && audioOnly)
        {
            Console.WriteLine("[失败] --video-only 与 --audio-only 互斥（双缺席 = 无任何解码能力）。");
            options = null!;
            exitCode = 2;
            return false;
        }

        options = new ProbeOptions
        {
            File = file,
            Seconds = ParseDouble(args, "--seconds") ?? 8.0,
            UseSound = args.Contains("--sound"),
            UseGpu = args.Contains("--gpu"),
            Repeat = args.Contains("--repeat"),
            Verbose = args.Contains("-v") || args.Contains("--verbose"),
            NoFusion = args.Contains("--no-fusion"),
            Fastest = args.Contains("--fastest"),
            Analyze = args.Contains("--analyze"),
            GpuCopy = args.Contains("--gpu-copy"),
            GpuExport = args.Contains("--gpu-export"),
            GpuRetain = args.Contains("--gpu-retain"),
            VideoOnly = videoOnly,
            AudioOnly = audioOnly,
        };
        return true;
    }

    private static string? ParseOption(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static double? ParseDouble(string[] args, string name)
    {
        var s = ParseOption(args, name);
        return double.TryParse(s, out var v) ? v : null;
    }
}
