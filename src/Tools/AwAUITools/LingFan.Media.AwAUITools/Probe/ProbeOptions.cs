using System.Globalization;

namespace LingFan.Media.AwAUITools;

/// <summary>
/// 探针命令行选项。
/// </summary>
internal sealed class ProbeOptions
{
    /// <summary>显式媒体文件路径；为空时使用输出目录内的 <c>Resources/Video/sample2.mp4</c>。</summary>
    public string? FilePath { get; private set; }

    /// <summary>播放与截图总时长（秒）。Apple 运行时首次 Metal 着色管线编译较慢，默认留足播放时间。</summary>
    public double DurationSeconds { get; private set; } =
        OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? 35 : 12;

    /// <summary>是否启用硬件解码与零拷贝通道（Windows: FFmpeg D3D11VA；Apple: VideoToolbox + Metal；Android: MediaCodec + AHB；Linux: FFmpeg VAAPI + Vulkan 共享表面）。</summary>
    public bool HardwareAcceleration { get; private set; } = true;

    /// <summary>AwAUI 是否使用 GPU 渲染后端（D3D11 / Metal / GLES / Vulkan）；false 时走软件光栅后端。</summary>
    public bool GpuRenderer { get; private set; } = true;

    /// <summary>截图输出目录；为空时不截图。</summary>
    public string? ShotDirectory { get; private set; }

    /// <summary>解析命令行。</summary>
    /// <param name="args">进程参数。</param>
    /// <returns>解析后的选项。</returns>
    public static ProbeOptions Parse(string[] args)
    {
        var options = new ProbeOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--file":
                    options.FilePath = NextValue(args, ref i, arg);
                    break;
                case "--duration":
                    options.DurationSeconds = double.Parse(NextValue(args, ref i, arg), CultureInfo.InvariantCulture);
                    break;
                case "--no-hw":
                    options.HardwareAcceleration = false;
                    break;
                case "--software":
                    options.GpuRenderer = false;
                    break;
                case "--shot-dir":
                    options.ShotDirectory = NextValue(args, ref i, arg);
                    break;
                default:
                    throw new ArgumentException($"未知选项：{arg}");
            }
        }

        if (!(options.DurationSeconds > 0) || double.IsInfinity(options.DurationSeconds))
            throw new ArgumentOutOfRangeException(nameof(args), "--duration 必须为正数。");
        return options;
    }

    /// <summary>Android 宿主按 Intent 选项构造探针参数。</summary>
    /// <param name="filePath">要播放的本地媒体路径。</param>
    /// <param name="hardwareAcceleration">是否使用硬件解码与零拷贝。</param>
    /// <param name="gpuRenderer">AwAUI 是否使用 GLES GPU 后端。</param>
    /// <param name="durationSeconds">播放总时长（秒）。</param>
    /// <returns>构造后的选项。</returns>
    internal static ProbeOptions ForAndroid(
        string filePath, bool hardwareAcceleration, bool gpuRenderer, double durationSeconds = 12)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!(durationSeconds > 0) || double.IsInfinity(durationSeconds))
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), "durationSeconds 必须为正数。");

        return new ProbeOptions
        {
            FilePath = filePath,
            HardwareAcceleration = hardwareAcceleration,
            GpuRenderer = gpuRenderer,
            DurationSeconds = durationSeconds,
        };
    }

    /// <summary>当前运行模式的短标签（用于截图文件名）。</summary>
    public string ModeTag => (HardwareAcceleration ? "hw" : "sw") + (GpuRenderer ? "-gpu" : "-softui");

    /// <summary>解析出实际要播放的媒体路径。</summary>
    /// <returns>媒体文件的绝对路径。</returns>
    public string ResolveMediaPath()
    {
        if (!string.IsNullOrWhiteSpace(FilePath))
        {
            string full = Path.GetFullPath(FilePath);
            if (!File.Exists(full))
                throw new FileNotFoundException("指定的媒体文件不存在。", full);
            return full;
        }

        // Apple 应用包根目录不允许顶层 Resources；iOS 随包素材放在 Video/sample2.mp4。
        string preferred = OperatingSystem.IsIOS()
            ? Path.Combine(AppContext.BaseDirectory, "Video", "sample2.mp4")
            : Path.Combine(AppContext.BaseDirectory, "Resources", "Video", "sample2.mp4");
        if (File.Exists(preferred))
            return preferred;
        throw new FileNotFoundException("未找到探针默认素材 sample2.mp4。", preferred);
    }

    private static string NextValue(string[] args, ref int index, string option)
    {
        if (index + 1 >= args.Length)
            throw new ArgumentException($"{option} 缺少参数值。");
        return args[++index];
    }
}
