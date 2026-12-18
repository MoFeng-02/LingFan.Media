namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// 编解码能力查询绑定（OH_AVCapability 系列，libnative_media_codecbase.so）。
/// 声明按 OpenHarmony NDK native_avcapability.h 手写。能力对象由框架持有，调用方不销毁。
/// </summary>
internal static partial class OhosAvCapability
{
    /// <summary>按 MIME 与类别取能力对象。</summary>
    /// <param name="mime">编解码 MIME（ANSI）。</param>
    /// <param name="isEncoder">true=编码器，false=解码器。</param>
    /// <param name="category">类别（硬件/软件）。</param>
    /// <returns>能力对象指针；无匹配返回 Zero。</returns>
    [LibraryImport(OhosLibraries.CodecBase, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_AVCodec_GetCapabilityByCategory(string mime,
        [MarshalAs(UnmanagedType.U1)] bool isEncoder, OhosAvCodecCategory category);

    /// <summary>能力对象是否为硬件编解码器。</summary>
    /// <param name="capability">能力对象指针。</param>
    /// <returns>是否硬件。</returns>
    [LibraryImport(OhosLibraries.CodecBase)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static partial bool OH_AVCapability_IsHardware(nint capability);

    /// <summary>取能力对象对应的组件名（可用于 CreateByName 精确创建）。</summary>
    /// <param name="capability">能力对象指针。</param>
    /// <returns>组件名指针（框架持有，调用方不释放）；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.CodecBase)]
    internal static partial nint OH_AVCapability_GetName(nint capability);
}

/// <summary>
/// 编解码器类别（OH_AVCodecCategory，取值来自 NDK native_avcapability.h）。
/// </summary>
internal enum OhosAvCodecCategory
{
    /// <summary>硬件编解码器。</summary>
    Hardware = 0,

    /// <summary>软件编解码器。</summary>
    Software = 1,
}

/// <summary>
/// 像素格式（OH_AVPixelFormat，取值来自 NDK native_avformat.h）。
/// </summary>
internal enum OhosAvPixelFormat
{
    /// <summary>YUV420 三平面（I420）。</summary>
    YuvI420 = 1,

    /// <summary>NV12 半平面。</summary>
    Nv12 = 2,

    /// <summary>NV21 半平面。</summary>
    Nv21 = 3,

    /// <summary>Surface 不透明格式（仅 Surface 模式）。</summary>
    SurfaceFormat = 4,

    /// <summary>RGBA8888。</summary>
    Rgba = 5,

    /// <summary>RGBA1010102。</summary>
    Rgba1010102 = 6,
}

/// <summary>
/// 轨道媒体类型（OH_MediaType，取值来自 NDK native_avcodec_base.h）。
/// </summary>
internal enum OhosMediaType
{
    /// <summary>音频。</summary>
    Audio = 0,

    /// <summary>视频。</summary>
    Video = 1,

    /// <summary>字幕。</summary>
    Subtitle = 2,
}

/// <summary>
/// 音频采样格式（OH_BitsPerSample，取值来自 NDK native_avcodec_base.h）。
/// </summary>
internal enum OhosBitsPerSample
{
    /// <summary>无符号 8 位。</summary>
    U8 = 0,

    /// <summary>有符号 16 位小端（交错）。</summary>
    S16Le = 1,

    /// <summary>有符号 24 位小端（交错）。</summary>
    S24Le = 2,

    /// <summary>有符号 32 位小端（交错）。</summary>
    S32Le = 3,

    /// <summary>32 位浮点小端（交错）。</summary>
    F32Le = 4,
}
