namespace LingFan.Media.Abstractions;

/// <summary>
/// 解码偏好策略：以「解码成本分」判断内容是否超出软件解码的实时能力，从而决定是否「优先硬件加速」。
/// 成本分 = 宽 x 高 x 帧率 x 编码复杂度权重 x 位深权重。
/// </summary>
/// <remarks>
/// <para>只看分辨率的判据会漏掉高帧率（1440p@120）与高复杂度编码（AV1/HEVC），成本分综合分辨率、帧率、编码与位深三者：单位为加权像素/秒，10-bit 的软件解码成本约为 8-bit 的 1.3 倍，常见档位从 1080p@60 H265 的约 2 亿到 4K@60 H265 的约 8 亿，默认阈值 3 亿落在 2K@60 H265 附近。</para>
/// <para>语义为「优先硬件加速」（PreferHardware）而非「强制」：本策略只决定硬解是否应被尝试，能否真正硬解取决于运行时是否有可用的 GPU 设备上下文，且硬解失败时必须优雅回落软解。用户显式关闭硬件加速的意图始终优先——策略不会覆盖 <see cref="MediaPlayerOptions.EnableHardwareAcceleration"/> 的 false。</para>
/// <para>纯静态、无反射、无分配，符合 AOT 零警告要求。</para>
/// </remarks>
public static class DecodePreferencePolicy
{
    /// <summary>
    /// 默认软件解码能力阈值（成本分）。约等于 2K (2560x1440)@60 H265 8-bit 的加权值，作为「建议优先硬解」的默认起点；超过即视为软件解码在典型 CPU 上难以实时。
    /// </summary>
    public const long DefaultSoftwareDecodeThreshold = 300_000_000L;

    /// <summary>
    /// 计算视频轨道的解码成本分（加权像素/秒）。返回 0 表示信息不足（如轨道信息为空）。
    /// </summary>
    /// <param name="info">视频轨道详情（宽/高/帧率/像素格式）。</param>
    /// <param name="codec">视频编码；未知时按基准权重计。</param>
    public static long ComputeScore(VideoTrackInfo? info, VideoCodec? codec)
    {
        if (info is null || info.Width <= 0 || info.Height <= 0)
            return 0;

        long pixelsPerSecond = (long)info.Width * info.Height * Math.Max(1L, (long)Math.Round(info.FrameRate));
        double weighted = pixelsPerSecond * CodecWeight(codec) * BitDepthWeight(info.PixelFormat);
        return (long)weighted;
    }

    /// <summary>
    /// 内容是否超过软件解码实时能力阈值（应优先硬件加速）。
    /// </summary>
    /// <param name="info">视频轨道详情。</param>
    /// <param name="codec">视频编码。</param>
    /// <param name="threshold">阈值；null 使用 <see cref="DefaultSoftwareDecodeThreshold"/>。</param>
    public static bool ExceedsSoftwareDecodeCapability(VideoTrackInfo? info, VideoCodec? codec, long? threshold = null)
    {
        long t = threshold ?? DefaultSoftwareDecodeThreshold;
        return ComputeScore(info, codec) >= t;
    }

    /// <summary>像素格式的位深（视频域：10-bit 格式记 10，其余记 8）。</summary>
    /// <param name="format">像素格式。</param>
    /// <returns>位深：10-bit 格式返回 10，其余返回 8。</returns>
    public static int BitDepthOf(PixelFormat format) => format switch
    {
        PixelFormat.P010 => 10,
        PixelFormat.YUV420P10 => 10,
        _ => 8,
    };

    /// <summary>编码复杂度权重（软件解码相对成本）。值越大越依赖硬件加速。</summary>
    private static double CodecWeight(VideoCodec? codec) => codec switch
    {
        VideoCodec.H264 => 1.0,
        VideoCodec.H265 => 1.6,
        VideoCodec.VP9 => 1.4,
        VideoCodec.AV1 => 2.2,
        VideoCodec.MPEG2 => 1.2,
        VideoCodec.MPEG4 => 1.2,
        _ => 1.0,
    };

    /// <summary>位深权重：10-bit 比 8-bit 软件解码更贵约 30%。</summary>
    private static double BitDepthWeight(PixelFormat format) => format switch
    {
        PixelFormat.P010 => 1.3,
        PixelFormat.YUV420P10 => 1.3,
        _ => 1.0,
    };
}
