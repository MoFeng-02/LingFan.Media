namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// 音频编解码器绑定（OH_AudioCodec 系列，isEncoder=false 即解码器）。
/// 声明按 OpenHarmony NDK native_avcodec_audiocodec.h 手写；Buffer 模式 + 同步查询（API 20+）。
/// </summary>
internal static partial class OhosAudioCodec
{
    /// <summary>按 MIME 创建音频编解码器。</summary>
    /// <param name="mime">编解码 MIME（ANSI）。</param>
    /// <param name="isEncoder">true=编码器，false=解码器（C _Bool，1 字节）。</param>
    /// <returns>编解码器指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AudioCodec, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_AudioCodec_CreateByMime(string mime, [MarshalAs(UnmanagedType.U1)] bool isEncoder);

    /// <summary>查询编解码器是否有效（诊断句柄/状态用）。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="isValid">输出有效性。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_IsValid(nint codec, [MarshalAs(UnmanagedType.U1)] out bool isValid);

    /// <summary>按组件名创建音频编解码器。</summary>
    /// <param name="name">组件名（ANSI）。</param>
    /// <returns>编解码器指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AudioCodec, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_AudioCodec_CreateByName(string name);

    /// <summary>销毁编解码器。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Destroy(nint codec);

    /// <summary>配置解码器（采样率/声道数/采样格式/CODEC_CONFIG 等）。须在 Prepare 前调用。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="format">配置格式对象。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Configure(nint codec, nint format);

    /// <summary>准备内部资源。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Prepare(nint codec);

    /// <summary>启动解码。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Start(nint codec);

    /// <summary>停止解码（回到 Prepared）。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Stop(nint codec);

    /// <summary>清空输入输出缓冲（随后须 Start 恢复）。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Flush(nint codec);

    /// <summary>重置到 Initialized。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_Reset(nint codec);

    /// <summary>取当前输出格式描述（采样率/声道数/采样格式）。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <returns>格式对象指针（调用方负责销毁）；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial nint OH_AudioCodec_GetOutputDescription(nint codec);

    /// <summary>同步查询可用输入缓冲索引。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="index">输出缓冲索引。</param>
    /// <param name="timeoutUs">超时（微秒）。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_QueryInputBuffer(nint codec, out uint index, long timeoutUs);

    /// <summary>取输入缓冲对象。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>缓冲指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial nint OH_AudioCodec_GetInputBuffer(nint codec, uint index);

    /// <summary>提交已填充的输入缓冲。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_PushInputBuffer(nint codec, uint index);

    /// <summary>同步查询可用输出缓冲索引。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="index">输出缓冲索引。</param>
    /// <param name="timeoutUs">超时（微秒）。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_QueryOutputBuffer(nint codec, out uint index, long timeoutUs);

    /// <summary>取输出缓冲对象。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>缓冲指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial nint OH_AudioCodec_GetOutputBuffer(nint codec, uint index);

    /// <summary>释放输出缓冲。</summary>
    /// <param name="codec">编解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AudioCodec)]
    internal static partial OhosAvErrCode OH_AudioCodec_FreeOutputBuffer(nint codec, uint index);
}
