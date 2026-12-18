namespace LingFan.Media.Backends.OpenHarmony.Interop;

/// <summary>
/// 媒体源与解封装器绑定（OH_AVSource / OH_AVDemuxer 系列）。
/// 声明按 OpenHarmony NDK native_avsource.h / native_avdemuxer.h 手写。
/// </summary>
internal static partial class OhosAvSource
{
    /// <summary>经用户自定义数据源创建媒体源。dataSource 生命周期须覆盖返回的 source。</summary>
    /// <param name="dataSource">数据源结构指针（size + readAt 回调）。</param>
    /// <returns>媒体源指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AvSource)]
    internal static partial nint OH_AVSource_CreateWithDataSource(nint dataSource);

    /// <summary>经用户自定义数据源创建媒体源（Ext 版，API 20+，userData 透传给回调）。
    /// dataSource 生命周期须覆盖返回的 source。</summary>
    /// <param name="dataSource">数据源结构指针（size + readAt 回调）。</param>
    /// <param name="userData">回调透传数据（本后端传 GCHandle 指针）。</param>
    /// <returns>媒体源指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AvSource)]
    internal static partial nint OH_AVSource_CreateWithDataSourceExt(nint dataSource, nint userData);

    /// <summary>销毁媒体源。</summary>
    /// <param name="source">媒体源指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AvSource)]
    internal static partial OhosAvErrCode OH_AVSource_Destroy(nint source);

    /// <summary>取文件级格式（轨道数/总时长等）。</summary>
    /// <param name="source">媒体源指针。</param>
    /// <returns>格式对象指针（调用方负责销毁）；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AvSource)]
    internal static partial nint OH_AVSource_GetSourceFormat(nint source);

    /// <summary>取指定轨道格式（MIME/宽高/采样率/CODEC_CONFIG 等）。</summary>
    /// <param name="source">媒体源指针。</param>
    /// <param name="trackIndex">轨道索引。</param>
    /// <returns>格式对象指针（调用方负责销毁）；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AvSource)]
    internal static partial nint OH_AVSource_GetTrackFormat(nint source, uint trackIndex);
}

/// <summary>
/// 解封装器绑定（OH_AVDemuxer 系列）。
/// </summary>
internal static partial class OhosAvDemuxer
{
    /// <summary>基于媒体源创建解封装器。</summary>
    /// <param name="source">媒体源指针。</param>
    /// <returns>解封装器指针；失败返回 Zero。</returns>
    [LibraryImport(OhosLibraries.AvDemuxer)]
    internal static partial nint OH_AVDemuxer_CreateWithSource(nint source);

    /// <summary>销毁解封装器。</summary>
    /// <param name="demuxer">解封装器指针。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AvDemuxer)]
    internal static partial OhosAvErrCode OH_AVDemuxer_Destroy(nint demuxer);

    /// <summary>选中轨道（读样前必须选中）。</summary>
    /// <param name="demuxer">解封装器指针。</param>
    /// <param name="trackIndex">轨道索引。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AvDemuxer)]
    internal static partial OhosAvErrCode OH_AVDemuxer_SelectTrackByID(nint demuxer, uint trackIndex);

    /// <summary>取消选中轨道。</summary>
    /// <param name="demuxer">解封装器指针。</param>
    /// <param name="trackIndex">轨道索引。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AvDemuxer)]
    internal static partial OhosAvErrCode OH_AVDemuxer_UnselectTrackByID(nint demuxer, uint trackIndex);

    /// <summary>读取指定轨道的下一个采样到缓冲（成功后自动推进到下一帧；属性经缓冲读出）。</summary>
    /// <param name="demuxer">解封装器指针。</param>
    /// <param name="trackIndex">轨道索引。</param>
    /// <param name="sample">接收缓冲（OH_AVBuffer）。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AvDemuxer)]
    internal static partial OhosAvErrCode OH_AVDemuxer_ReadSampleBuffer(nint demuxer, uint trackIndex, nint sample);

    /// <summary>全部已选轨道定位到指定时间。</summary>
    /// <param name="demuxer">解封装器指针。</param>
    /// <param name="millisecond">目标时间（毫秒，相对文件起点）。</param>
    /// <param name="mode">定位模式。</param>
    /// <returns>错误码。</returns>
    [LibraryImport(OhosLibraries.AvDemuxer)]
    internal static partial OhosAvErrCode OH_AVDemuxer_SeekToTime(nint demuxer, long millisecond, OhosAvSeekMode mode);
}

/// <summary>
/// 定位模式（OH_AVSeekMode，取值来自 NDK native_avcodec_base.h）。
/// </summary>
internal enum OhosAvSeekMode
{
    /// <summary>下一个同步帧。</summary>
    NextSync = 0,

    /// <summary>前一个同步帧。</summary>
    PreviousSync = 1,

    /// <summary>最近的同步帧。</summary>
    ClosestSync = 2,
}
