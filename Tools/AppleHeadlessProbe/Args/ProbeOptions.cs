namespace AppleHeadlessProbe.Args;

/// <summary>
/// 探针命令行选项（解析一次，全程只读）。
/// </summary>
/// <remarks>
/// 参数前缀两个短横线（与探针家族口径一致）。所有路径类参数支持相对路径（相对进程工作目录）。
/// </remarks>
internal sealed class ProbeOptions
{
    /// <summary>媒体文件路径（必填，无默认——CI 与本机素材位置不同，显式传入避免误读）。</summary>
    public required string File { get; init; }

    /// <summary>证据包输出目录（日志/指标/抽帧/判定全部落在此目录下）。</summary>
    public required string EvidenceDir { get; init; }

    /// <summary>播放观察上限秒数（防挂死兜底；自然 Ended 优先，超时判 FAIL）。</summary>
    public double TimeoutSeconds { get; init; } = 120;

    /// <summary>抽帧间隔：每 N 个呈现帧落盘一张 PNG（首帧恒落盘）。</summary>
    public int SaveEvery { get; init; } = 25;

    /// <summary>抽帧张数上限（防磁盘膨胀；0=不限）。</summary>
    public int MaxSavedFrames { get; init; } = 60;

    /// <summary>是否逐帧录制原始像素（frame_NNNNN.raw + index.csv，供 CI 内 ffmpeg 合成完整播放录像）。</summary>
    public bool RecordRaw { get; init; }

    /// <summary>日志明细级别（true=Debug，false=Information）。</summary>
    public bool Verbose { get; init; }

    /// <summary>GPU 帧所有权验收：回调内 TryClone 跨回调零拷贝持有管线 Metal 帧（探针共享检查器）。</summary>
    public bool GpuRetain { get; init; }

    /// <summary>GPU 帧独立副本验收：回调内 TryCopy 形成独立副本，逐帧比较原始像素、句柄独立性与二次复制。</summary>
    public bool GpuCopy { get; init; }

    /// <summary>Apple 中立承载所有权契约自检：真实原生对象验证 IOSurface/CVPixelBuffer/MetalTexture 承载的计数门控与归零续体。</summary>
    public bool CarrierCheck { get; init; }

    /// <summary>从命令行解析选项；缺必填项返回 null 并由调用方打印用法。</summary>
    /// <param name="args">命令行参数。</param>
    /// <returns>解析成功的选项；缺 --file 或 --evidence-dir 时为 null。</returns>
    public static ProbeOptions? Parse(string[] args)
    {
        string? file = Option(args, "--file");
        string? evidence = Option(args, "--evidence-dir");
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(evidence))
            return null;

        return new ProbeOptions
        {
            File = file,
            EvidenceDir = evidence,
            TimeoutSeconds = Number(args, "--timeout") ?? 120,
            SaveEvery = (int)(Number(args, "--save-every") ?? 25),
            MaxSavedFrames = (int)(Number(args, "--max-frames") ?? 60),
            RecordRaw = args.Contains("--record-raw"),
            Verbose = args.Contains("-v") || args.Contains("--verbose"),
            GpuRetain = args.Contains("--gpu-retain"),
            GpuCopy = args.Contains("--gpu-copy"),
            CarrierCheck = args.Contains("--carrier-check"),
        };
    }

    private static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name) return args[i + 1];
        return null;
    }

    private static double? Number(string[] args, string name)
        => double.TryParse(Option(args, name), out var v) ? v : null;
}
