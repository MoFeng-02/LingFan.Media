namespace LingFan.Media.Backends.OpenHarmony;

/// <summary>
/// OpenHarmony 后端专用编解码 MIME 与契约枚举映射（纯托管，无原生依赖）。
/// </summary>
/// <remarks>
/// <para>MIME 字面量与 NDK native_avcodec_base.h 的 OH_AVCODEC_MIMETYPE_* 常量值一致
/// （video/avc、video/hevc、audio/mp4a-latm 等，OpenHarmony 沿用了 Android MediaFormat 的 MIME 命名）。</para>
/// <para>解封装轨道解析用本映射把原生 MIME 归类；解码器创建用反向映射取 MIME。
/// 未知 MIME 显式返回 Unknown，不猜测。</para>
/// </remarks>
internal static class OpenHarmonyCodecMaps
{
    /// <summary>H.264/AVC 视频 MIME。</summary>
    public const string MimeVideoAvc = "video/avc";

    /// <summary>H.265/HEVC 视频 MIME。</summary>
    public const string MimeVideoHevc = "video/hevc";

    /// <summary>AV1 视频 MIME。</summary>
    public const string MimeVideoAv1 = "video/av01";

    /// <summary>VP9 视频 MIME。</summary>
    public const string MimeVideoVp9 = "video/x-vnd.on2.vp9";

    /// <summary>MPEG-4 Part 2 视频 MIME。</summary>
    public const string MimeVideoMpeg4 = "video/mp4v-es";

    /// <summary>AAC 音频 MIME。</summary>
    public const string MimeAudioAac = "audio/mp4a-latm";

    /// <summary>MP3 音频 MIME。</summary>
    public const string MimeAudioMpeg = "audio/mpeg";

    /// <summary>FLAC 音频 MIME。</summary>
    public const string MimeAudioFlac = "audio/flac";

    /// <summary>Opus 音频 MIME。</summary>
    public const string MimeAudioOpus = "audio/opus";

    /// <summary>Vorbis 音频 MIME。</summary>
    public const string MimeAudioVorbis = "audio/vorbis";

    /// <summary>AC-3 音频 MIME。</summary>
    public const string MimeAudioAc3 = "audio/ac3";

    /// <summary>原始 PCM 音频 MIME。</summary>
    public const string MimeAudioRaw = "audio/raw";

    /// <summary>MIME 转视频编解码枚举（非视频或未知返回 Unknown）。</summary>
    /// <param name="mime">原生 MIME 字符串。</param>
    /// <returns>视频编解码枚举。</returns>
    public static VideoCodec MimeToVideoCodec(string? mime)
        => mime switch
        {
            MimeVideoAvc => VideoCodec.H264,
            MimeVideoHevc => VideoCodec.H265,
            MimeVideoAv1 => VideoCodec.AV1,
            MimeVideoVp9 => VideoCodec.VP9,
            MimeVideoMpeg4 => VideoCodec.MPEG4,
            _ => VideoCodec.Unknown,
        };

    /// <summary>MIME 转音频编解码枚举（非音频或未知返回 Unknown）。</summary>
    /// <param name="mime">原生 MIME 字符串。</param>
    /// <returns>音频编解码枚举。</returns>
    public static AudioCodec MimeToAudioCodec(string? mime)
        => mime switch
        {
            MimeAudioAac => AudioCodec.AAC,
            MimeAudioMpeg => AudioCodec.MP3,
            MimeAudioFlac => AudioCodec.FLAC,
            MimeAudioOpus => AudioCodec.Opus,
            MimeAudioVorbis => AudioCodec.Vorbis,
            MimeAudioAc3 => AudioCodec.AC3,
            MimeAudioRaw => AudioCodec.PCM,
            _ => AudioCodec.Unknown,
        };

    /// <summary>视频编解码枚举转 MIME（不支持返回 null，调用方显式拒绝）。</summary>
    /// <param name="codec">视频编解码枚举。</param>
    /// <returns>MIME 或 null。</returns>
    public static string? VideoCodecToMime(VideoCodec codec)
        => codec switch
        {
            VideoCodec.H264 => MimeVideoAvc,
            VideoCodec.H265 => MimeVideoHevc,
            VideoCodec.AV1 => MimeVideoAv1,
            VideoCodec.VP9 => MimeVideoVp9,
            VideoCodec.MPEG4 => MimeVideoMpeg4,
            _ => null,
        };

    /// <summary>音频编解码枚举转 MIME（不支持返回 null，调用方显式拒绝）。</summary>
    /// <param name="codec">音频编解码枚举。</param>
    /// <returns>MIME 或 null。</returns>
    public static string? AudioCodecToMime(AudioCodec codec)
        => codec switch
        {
            AudioCodec.AAC => MimeAudioAac,
            AudioCodec.MP3 => MimeAudioMpeg,
            AudioCodec.FLAC => MimeAudioFlac,
            AudioCodec.Opus => MimeAudioOpus,
            AudioCodec.Vorbis => MimeAudioVorbis,
            AudioCodec.AC3 => MimeAudioAc3,
            AudioCodec.PCM => MimeAudioRaw,
            _ => null,
        };

    /// <summary>MIME 转轨道类型（前缀判定；未知返回 null）。</summary>
    /// <param name="mime">原生 MIME 字符串。</param>
    /// <returns>轨道类型或 null。</returns>
    public static TrackType? MimeToTrackType(string? mime)
    {
        if (string.IsNullOrEmpty(mime)) return null;
        if (mime!.StartsWith("video/", StringComparison.Ordinal)) return TrackType.Video;
        if (mime.StartsWith("audio/", StringComparison.Ordinal)) return TrackType.Audio;
        if (mime.StartsWith("text/", StringComparison.Ordinal)
            || mime.StartsWith("application/", StringComparison.Ordinal)) return TrackType.Subtitle;
        return null;
    }

    /// <summary>容器 MIME 转容器枚举（未知返回 Unknown）。</summary>
    /// <param name="mime">容器 MIME（如 video/mp4）。</param>
    /// <returns>容器枚举。</returns>
    public static ContainerFormat MimeToContainerFormat(string? mime)
        => mime switch
        {
            "video/mp4" or "audio/mp4" or "video/quicktime" => ContainerFormat.MP4,
            "video/x-matroska" or "audio/x-matroska" => ContainerFormat.MKV,
            "video/webm" or "audio/webm" => ContainerFormat.WebM,
            "video/avi" => ContainerFormat.AVI,
            "video/mp2t" => ContainerFormat.TS,
            "video/x-flv" => ContainerFormat.FLV,
            _ => ContainerFormat.Unknown,
        };
}