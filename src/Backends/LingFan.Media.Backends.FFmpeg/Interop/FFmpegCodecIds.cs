using System.Collections.Generic;

namespace LingFan.Media.Backends.FFmpeg.Interop;

/// <summary>
/// 编解码器 ID 的运行时解析：<c>AVCodecID</c> 的数值随 FFmpeg 主版本变化
/// （例如 8.x 与 9.x 的 HEVC/VP9/AV1 数值各不相同），不能写死为常量。
/// 原生库加载后按编解码器名向 libavcodec 查询真实数值 ID，供解封装映射与解码器查找共用。
/// </summary>
/// <remarks>
/// 首次访问须在 <see cref="FF"/> 原生库初始化之后（工厂创建与轨道解析都在初始化之后）。
/// 当前构建缺少某编解码器时解析结果为 <see cref="AVCodecID.AV_CODEC_ID_NONE"/>，由调用方按不支持处理。
/// </remarks>
internal static class FFmpegCodecIds
{
    private static readonly Lazy<Dictionary<string, AVCodecID>> ByName =
        new(Build, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>H.264 / AVC 视频。</summary>
    public static AVCodecID H264 => Resolve("h264");

    /// <summary>H.265 / HEVC 视频。</summary>
    public static AVCodecID H265 => Resolve("hevc");

    /// <summary>AV1 视频。</summary>
    public static AVCodecID AV1 => Resolve("av1");

    /// <summary>VP9 视频。</summary>
    public static AVCodecID VP9 => Resolve("vp9");

    /// <summary>MPEG-2 视频。</summary>
    public static AVCodecID MPEG2 => Resolve("mpeg2video");

    /// <summary>MPEG-4 Part 2 视频。</summary>
    public static AVCodecID MPEG4 => Resolve("mpeg4");

    /// <summary>AAC 音频。</summary>
    public static AVCodecID AAC => Resolve("aac");

    /// <summary>MPEG Audio Layer III（MP3）音频。</summary>
    public static AVCodecID MP3 => Resolve("mp3");

    /// <summary>MPEG Audio Layer II 音频。</summary>
    public static AVCodecID MP2 => Resolve("mp2");

    /// <summary>Opus 音频。</summary>
    public static AVCodecID Opus => Resolve("opus");

    /// <summary>FLAC 无损音频。</summary>
    public static AVCodecID FLAC => Resolve("flac");

    /// <summary>Vorbis 音频。</summary>
    public static AVCodecID Vorbis => Resolve("vorbis");

    /// <summary>AC-3（Dolby Digital）音频。</summary>
    public static AVCodecID AC3 => Resolve("ac3");

    /// <summary>PCM 有符号 16bit 小端音频。</summary>
    public static AVCodecID PcmS16LE => Resolve("pcm_s16le");

    /// <summary>PCM 有符号 24bit 小端音频。</summary>
    public static AVCodecID PcmS24LE => Resolve("pcm_s24le");

    /// <summary>PCM 有符号 32bit 小端音频。</summary>
    public static AVCodecID PcmS32LE => Resolve("pcm_s32le");

    /// <summary>SubRip（SRT）字幕。</summary>
    public static AVCodecID SubRip => Resolve("subrip");

    /// <summary>ASS 字幕。</summary>
    public static AVCodecID ASS => Resolve("ass");

    /// <summary>SSA 字幕。</summary>
    public static AVCodecID SSA => Resolve("ssa");

    /// <summary>WebVTT 字幕。</summary>
    public static AVCodecID WebVTT => Resolve("webvtt");

    /// <summary>蓝光 HDMV PGS 图形字幕。</summary>
    public static AVCodecID PGS => Resolve("hdmv_pgs_subtitle");

    /// <summary>DVD 图形字幕。</summary>
    public static AVCodecID VobSub => Resolve("dvd_subtitle");

    /// <summary>DVB 图形字幕。</summary>
    public static AVCodecID DvbSubtitle => Resolve("dvb_subtitle");

    private static AVCodecID Resolve(string name) =>
        ByName.Value.TryGetValue(name, out AVCodecID id) ? id : AVCodecID.AV_CODEC_ID_NONE;

    private static Dictionary<string, AVCodecID> Build()
    {
        string[] names =
        {
            "h264", "hevc", "av1", "vp9", "mpeg2video", "mpeg4",
            "aac", "mp3", "mp2", "opus", "flac", "vorbis", "ac3",
            "pcm_s16le", "pcm_s24le", "pcm_s32le",
            "subrip", "ass", "ssa", "webvtt", "hdmv_pgs_subtitle", "dvd_subtitle", "dvb_subtitle",
        };

        var map = new Dictionary<string, AVCodecID>(names.Length, StringComparer.Ordinal);
        foreach (string name in names)
        {
            unsafe
            {
                AVCodecDescriptor* descriptor = FF.avcodec_descriptor_get_by_name(name);
                if (descriptor != null)
                    map[name] = descriptor->id;
            }
        }
        return map;
    }
}
