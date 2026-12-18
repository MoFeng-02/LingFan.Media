namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// 视频解码器绑定（OH_VideoDecoder 系列）。声明按 OpenHarmony NDK native_avcodec_videodecoder.h 手写。
/// 本后端使用 Buffer 模式 + 同步查询（QueryInputBuffer/QueryOutputBuffer，API 20+），
/// 不注册回调、不设 Surface；Surface 模式与零拷贝路径由后续里程碑另行承载。
/// </summary>
internal static partial class OhosVideoDecoder
{
    /// <summary>按 MIME 创建视频解码器。</summary>
    /// <param name="mime">编解码 MIME（ANSI）。</param>
    /// <returns>解码器指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_VideoDecoder_CreateByMime(string mime);

    /// <summary>按解码器组件名创建（能力查询选定软/硬组件时使用）。</summary>
    /// <param name="name">组件名（ANSI）。</param>
    /// <returns>解码器指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OH_VideoDecoder_CreateByName(string name);

    /// <summary>销毁解码器。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Destroy(nint codec);

    /// <summary>配置解码器（宽高/像素格式/CODEC_CONFIG 等）。须在 Prepare 前调用。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="format">配置格式对象。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Configure(nint codec, nint format);

    /// <summary>准备内部资源（Configured 到 Prepared）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Prepare(nint codec);

    /// <summary>启动解码（Prepared/Flushed 到 Running）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Start(nint codec);

    /// <summary>停止解码（回到 Prepared）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Stop(nint codec);

    /// <summary>清空输入输出缓冲（Executing 内回到 Flushed；随后须 Start 恢复）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Flush(nint codec);

    /// <summary>重置到 Initialized（配置丢失，须重新 Configure）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_Reset(nint codec);

    /// <summary>取当前输出格式描述（宽高/stride/sliceHeight/picWidth/picHeight/像素格式/色彩键）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <returns>格式对象指针（调用方负责 OH_AVFormat_Destroy）；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial nint OH_VideoDecoder_GetOutputDescription(nint codec);

    /// <summary>同步查询可用输入缓冲索引。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="index">输出缓冲索引。</param>
    /// <param name="timeoutUs">超时（微秒）；0 立即返回，负值无限等待。</param>
    /// <returns>错误码（TryAgainLater 表示暂无可用缓冲）。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_QueryInputBuffer(nint codec, out uint index, long timeoutUs);

    /// <summary>取输入缓冲对象（索引来自 QueryInputBuffer）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>缓冲指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial nint OH_VideoDecoder_GetInputBuffer(nint codec, uint index);

    /// <summary>提交已填充的输入缓冲（属性须先经 OH_AVBuffer_SetBufferAttr 写入）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_PushInputBuffer(nint codec, uint index);

    /// <summary>同步查询可用输出缓冲索引。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="index">输出缓冲索引。</param>
    /// <param name="timeoutUs">超时（微秒）；0 立即返回，负值无限等待。</param>
    /// <returns>错误码（TryAgainLater 表示暂无输出）。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_QueryOutputBuffer(nint codec, out uint index, long timeoutUs);

    /// <summary>取输出缓冲对象（索引来自 QueryOutputBuffer）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>缓冲指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial nint OH_VideoDecoder_GetOutputBuffer(nint codec, uint index);

    /// <summary>释放输出缓冲（Buffer 模式必须调用以归还缓冲）。</summary>
    /// <param name="codec">解码器指针。</param>
    /// <param name="index">缓冲索引。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.VideoDecoder)]
    internal static partial OhosAvErrCode OH_VideoDecoder_FreeOutputBuffer(nint codec, uint index);
}
