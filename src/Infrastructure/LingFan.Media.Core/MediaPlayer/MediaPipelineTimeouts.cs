namespace LingFan.Media.Core;

/// <summary>
/// 管线释放超时常量（Core 侧）。
/// </summary>
/// <remarks>
/// <para>超时为固定内部常量，不暴露到 <c>MediaPlayerOptions</c>（不属于公开配置面）。</para>
/// <para>注意：MF 后端的「原生 drain / 调度器 Join」超时是另一组常量，位于
/// <c>LingFan.Media.Backends.MediaFoundation.Concurrency.MediaPipelineTimeouts</c>；
/// 本类只覆盖 Core 侧管线线程 / Task 的等待，二者互不依赖（跨程序集、均为 internal）。</para>
/// <para>安全性说明：这些超时**不是**安全依赖。对实现 <c>NativeCallGate</c> 两阶段关闭协议的后端
/// （MediaFoundation 等），即便全部超时，原生指针也不会被 use-after-free 释放（超时即有意泄漏，不释放）；
/// 无闸后端（FFmpeg 等）的原生关闭安全由各自关闭路径保证，不依赖本类超时。
/// 管线侧 join 超时则有意保留解码锁/CTS 不释放（见 VideoPipeline/AudioPipeline 的 Dispose），避免与在途操作竞态。
/// 本类超时只影响「泄漏概率」与「关闭延迟」。</para>
/// </remarks>
internal static class MediaPipelineTimeouts
{
    /// <summary>等待管线线程退出（DisposeAsync 步骤 1 <c>Step_StopPipelinesAsync</c>）的超时。</summary>
    public static readonly TimeSpan PipelineJoin = TimeSpan.FromSeconds(5);

    /// <summary>同步 <c>Dispose</c> / <c>CleanupAsync</c> 等待管线 Task（含 BufferManager.ReaderTask）退出的超时。</summary>
    public static readonly TimeSpan PipelineTaskWait = TimeSpan.FromSeconds(2);

    /// <summary>Dispose 族等待操作级串行化锁（<c>_operationLock</c>）的上限：常见情形等在途
    /// Open/Play/Seek 收尾后再释放；超时仍继续释放（各步防御式 try-catch + 管线 join 自有超时），
    /// 保证 Dispose 永不挂起（含事件回调内同步阻塞 Dispose 的病态重入）。</summary>
    public static readonly TimeSpan OperationLockWait = TimeSpan.FromSeconds(5);
}
