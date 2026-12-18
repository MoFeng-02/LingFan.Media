using System.Runtime.CompilerServices;

namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// OpenHarmony 多媒体 NDK 原生库名常量（[LibraryImport] 的库名实参必须是编译期常量，集中于此）。
/// </summary>
/// <remarks>
/// 库名与 OpenHarmony NDK sysroot 的 usr/lib 目录一致；运行时由系统链接器解析。
/// 键名常量（OH_MD_KEY_*）不在此处：原生库以导出符号（const char* 变量）形式提供，
/// 见 <see cref="OhosMediaKeys"/> 的符号读取。
/// </remarks>
internal static class OhosLibraries
{
    /// <summary>AVFormat / AVBuffer / AVMemory（媒体基础对象）。</summary>
    public const string MediaCore = "libnative_media_core.so";

    /// <summary>AVCodec 键名符号与能力查询（OH_AVCapability 系列）。</summary>
    public const string CodecBase = "libnative_media_codecbase.so";

    /// <summary>视频解码器（OH_VideoDecoder 系列）。</summary>
    public const string VideoDecoder = "libnative_media_vdec.so";

    /// <summary>音频编解码器（OH_AudioCodec 系列，isEncoder=false 即解码器）。</summary>
    public const string AudioCodec = "libnative_media_acodec.so";

    /// <summary>媒体源（OH_AVSource 系列）。</summary>
    public const string AvSource = "libnative_media_avsource.so";

    /// <summary>解封装器（OH_AVDemuxer 系列）。</summary>
    public const string AvDemuxer = "libnative_media_avdemuxer.so";

    /// <summary>C 运行库（平台探测用符号解析）。</summary>
    public const string LibC = "libc.so";
}
