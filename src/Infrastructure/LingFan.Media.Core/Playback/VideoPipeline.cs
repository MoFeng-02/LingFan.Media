using System;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// 视频处理管线。从 BufferManager 包队列读取视频包 -> Decoder 解码 -> FrameQueue ->
/// Synchronizer 同步 -> Renderer 呈现。
/// </summary>
/// <remarks>
/// <para>Start/Pause/Stop/ResumeAfterSeek 与呈现热路径为同步；ResetForSeekAsync（定位复位）、
/// WaitForPrerollAsync/WaitForFirstFramePresentedAsync（启动编排等待）为真异步 Task；
/// DisposeAsync 为契约兼容，内部走同步清理路径。</para>
/// <para>Start() 同时处理首次启动和恢复暂停。Stop() 只调 cts.Cancel（fire-and-forget）。</para>
/// <para>线程 join（5s 超时）在 MediaPlayer.DisposeAsync 第1步中处理，不在 Stop() 中。</para>
/// <para>丢帧和 Present 后的帧通过 ReturnFrame 归还到 FramePool或 Dispose。</para>
/// </remarks>
public sealed partial class VideoPipeline : IAsyncDisposable, IDisposable
{
    private volatile Channel<MediaPacket> _packetQueue;
    private readonly IVideoDecoder _decoder;
    private readonly IVideoRenderer _renderer;
    private readonly FrameQueue _frameQueue;
    private readonly Synchronizer _synchronizer;
    private readonly IMediaClock _clock;
    private readonly ILogger<VideoPipeline> _logger;
    private readonly IFramePool<VideoFrame>? _framePool;
    private readonly IReadOnlyList<Func<VideoFrame, VideoFrame?>>? _processors;
    private readonly Action? _processorReset;
    private readonly Action<VideoFrame>? _videoFrameSink;
    private volatile bool _pendingProcessorReset;

    private CancellationTokenSource _cts = new();
    private Task? _pipelineTask;
    private Task? _decodeTask;
    private volatile bool _decodeDone;
    private volatile bool _eosReached;     // EOS 意图（包源结束）已到达：让 Drop->Present 保护覆盖整个 DRAIN 窗口
    // 自然完成标志：仅当管线因"流末耗尽"正常退出（非 Stop/Dispose 取消）时才置位，
    // 用于区分 Ended（自然结束）与取消退出，避免停止/释放时误触发 Completed 事件。
    private bool _completedNaturally;
    // 故障标志：解码/呈现循环因异常退出时置位（运行代号保护，仅当轮生效）。
    // 置位后本轮不得再走「自然完成」收尾；定位复位/重新启动时清零。
    private volatile bool _faulted;
    // 运行代号：每次启动消费循环自增。循环线程在收尾时用它判断自己是否仍属于「当前这一轮」，
    // 从而让定位复位重启后的新循环不被上一轮的迟到收尾改写状态（否则新循环会立刻判为已结束）。
    private int _runId;
    // 解码消费循环存活标志：仅由当轮解码循环在自己的收尾处置 false。
    // 恢复呈现时必须以它判断是否需要重拉循环——只看 _isRunning 会漏掉
    // 「解码循环已退出、呈现循环仍在空转」的形态，那种形态下帧队列永远不会再被填充。
    private volatile bool _decodeLoopAlive;
    // 解码循环重建是否正在进行：仅用于「重建链已在跑」时阻止再起第二条重建链。
    // 重建期间 _decodeLoopAlive 保持 false——新的解码循环尚未真正启动，不能对外自述健康，
    // 否则上层（恢复呈现、启动）会误判解码仍健在，只解除暂停而不再重拉循环。
    private volatile bool _decodeRestarting;
    // 解码重建序号：重建链可能被后来的重建取代（旧链在新循环收尾后才走到 finally），
    // 只有仍是最新一次重建的链才允许清除 _decodeRestarting，避免旧链把新一轮的标记抹掉。
    private int _decodeRestartId;
    // 定位复位时等待消费循环退出的上限。超时后照常继续复位：运行代号已作废旧轮，
    // 旧线程即使残留也不会再改动新一轮状态。
    private static readonly TimeSpan LoopStopTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 前向解码缓冲目标深度（帧数）。解码生产者（<see cref="DecodeLoop"/>）将帧队列维持在
    /// 此深度，使呈现消费者（<see cref="PipelineLoop"/>）永不被解码延迟阻塞 —— 这是消除
    /// 「卡/回退」残余抖动的关键：解码与呈现彻底解耦到两条线程。
    /// </summary>
    /// <remarks>可通过 <c>LINGFAN_VIDEO_AHEAD</c> 覆盖（1~30，默认 6 约等于 250ms@24fps 余量）。</remarks>
    private static readonly int TargetDepth = ParseTargetDepth();
    // EOS 时序诊断（LINGFAN_EOS_DIAG=1）：记录自然完成瞬间的「主时钟位置」，定位偶发提前结束成因。
    // 纯诊断：仅 env 置 1 时开启；生产路径恒为 false，不改变任何控制流/时序。
    private static readonly bool EosDiagEnabled =
        string.Equals(Environment.GetEnvironmentVariable("LINGFAN_EOS_DIAG"), "1", StringComparison.Ordinal);
    // A/V 同步诊断（LINGFAN_SYNC_DIAG=1）：呈现瞬间记录「视频帧 PTS - 音频主时钟」= 用户实际感知的音画偏差。
    // delta>0 说明视频领先音频；delta<0 说明视频落后；全程单调增长说明时钟速率漂移。纯诊断。
    private static readonly bool SyncDiagEnabled =
        string.Equals(Environment.GetEnvironmentVariable("LINGFAN_SYNC_DIAG"), "1", StringComparison.Ordinal);
    private volatile bool _isRunning;
    private volatile bool _isPaused;
    private TaskCompletionSource<bool>? _pauseAckTcs;
    // 重播无缝衔接：**首帧门控 + 视频预滚动**。
    // 重播路径下 SeekAsync 会先 Stop 再重启 demuxer 读取线程、并 Reset 解码器，视频首帧要较长时间才产出；
    // 若音频设备（= 主时钟源 GetPlaybackPositionDirect）先从 0ms 起跑，
    // 起始空窗内的帧会被 Synchronizer 全判 Drop，屏幕停在上一次播放的末帧后突跳。
    // 因此 MediaPipelineHost.StartAsync 的编排为「视频先起 -> 等预滚动 -> 放行视频呈现（主时钟约等于0 瞬态）
    // -> 再启动音频设备」，把首帧预热**吸收在 PlayAsync 内部**（主时钟尚未起跑，不计入播放时间线），
    // 音频就绪后首帧与音频同刻出现。首播时包队列已在 OpenAsync 阶段暖好，预滚动瞬时满足。
    private volatile bool _audioReadySignaled;   // 由 MediaPipelineHost 在音频设备启动后置位（跨线程写）
    private volatile bool _audioGateOpened;      // 呈现线程已通过门控（Start 复位，之后仅呈现线程读写）
    private volatile bool _firstFramePresented;  // 首帧已真正上屏（ProcessFrame 首次 Present 后置位，供 A/V 启动对齐）
    private TaskCompletionSource<bool>? _firstFramePresentedTcs;  // 音频编排等待点（Start 重建）
    // 预滚动帧数下限：等帧队列预热到该深度再启动音频设备（吸收重播的重定位+解码开销）。
    //
    // 预滚动深度与前向缓冲目标对齐（= TargetDepth）：起播瞬间队列即满，
    // 具备抵抗启动期解码产出波动（启动期解码偏慢）的余量。深度过浅（如固定 2 帧）时
    // 呈现一开跑即吃光预滚动帧、解码来不及补，队列见底 -> 呈现线程空等 + 帧 PTS 落后被判 Drop，
    // 启动期掉帧。代价为约 (TargetDepth-2)x帧间隔 的起播延迟，换来启动期不掉帧。
    private static readonly int VideoPrerollFrames = TargetDepth;
    // 预滚动等待上限：超时即放行启动音频，宁可轻微不同步也绝不卡住播放（解码异常/无视频帧时兜底）。
    private const int VideoPrerollTimeoutMs = 2000;
    // 门控等待上限：SignalAudioReady 因音频启动异常未被调用时的兜底，绝不让呈现线程永久阻塞。
    private const int AudioGateTimeoutMs = 3000;

    /// <summary>
    /// 解码锁：确保 DecodeAsync 与 Reset 不会并发执行。
    /// PipelineLoop 在解码+入队期间持有锁，定位复位 在 Clear+Reset 前获取锁。
    /// 即使暂停确认超时（管线线程卡在长解码中），锁也能确保安全。
    /// </summary>
    private readonly SemaphoreSlim _decodeLock = new(1, 1);
    private volatile bool _pendingDecoderReset;
    private bool _disposed;
    // 释放进行中：抑制收尾期故障上报（释放竞态引发的异常不得经 Faulted 污染播放器状态）。
    private volatile bool _disposing;
    // 在途消费循环计数（呈现循环 + 解码循环）。归零表示两条循环都已退出，
    // 外部（MediaPlayer 释放路径）据此判定解码器不再被任何线程使用，才可 Flush/Dispose。
    private int _activeLoopCount;

    /// <summary>
    /// 消费循环是否已全部退出（无在途解码/呈现线程）。释放路径用它作为释放解码器的安全判据。
    /// </summary>
    internal bool IsQuiescent => System.Threading.Volatile.Read(ref _activeLoopCount) == 0;

    /// <summary>
    /// 初始化 <see cref="VideoPipeline"/> 的新实例。
    /// </summary>
    /// <param name="packetQueue">视频数据包队列（来自 BufferManager）。</param>
    /// <param name="decoder">视频解码器。</param>
    /// <param name="renderer">视频渲染器。</param>
    /// <param name="frameQueue">视频帧队列。</param>
    /// <param name="synchronizer">同步器。</param>
    /// <param name="clock">媒体时钟。</param>
    /// <param name="logger">日志器。</param>
    /// <param name="framePool">帧对象池。</param>
    /// <param name="processors">视频后处理链。
    /// 中立 BCL 委托，由 Video 模块把 <c>IVideoProcessor</c> 链转换而来，Core 不依赖 Video 模块。</param>
    /// <param name="processorReset">视频后处理状态重置委托（中立委托，可为 null）。由 Video 模块把各 <c>IVideoProcessor.Reset</c> 合并而来，
    /// 在 Seek/定位复位 的解码锁内调用，释放有状态处理器（帧率转换保留帧等）的跨位置残留。</param>
    /// <param name="videoFrameSink">视频帧出口回调（可为 null）。呈现路径的唯一出口：同步判定放行后帧交给本回调，
    /// 路由（无头计算 / Skia 软渲染 / D3D11 零拷贝 GPU 呈现）在回调内部完成；为 null 时帧静默归池、不呈现（测试/无 UI 调用方）。</param>
    public VideoPipeline(
        Channel<MediaPacket> packetQueue,
        IVideoDecoder decoder,
        IVideoRenderer renderer,
        FrameQueue frameQueue,
        Synchronizer synchronizer,
        IMediaClock clock,
        ILogger<VideoPipeline> logger,
        IFramePool<VideoFrame>? framePool = null,
        IReadOnlyList<Func<VideoFrame, VideoFrame?>>? processors = null,
        Action? processorReset = null,
        Action<VideoFrame>? videoFrameSink = null)
    {
        _packetQueue = packetQueue;
        _decoder = decoder;
        _renderer = renderer;
        _frameQueue = frameQueue;
        _synchronizer = synchronizer;
        _clock = clock;
        // 音画同步：呈现提前量 = 渲染后端真实「Present->上屏」端到端延迟
        // （IVideoRenderer.PresentationLatency，D3D11 取固定 40ms，覆盖最坏 vsync 相位与 Present/消费者管线路径，无头=0），
        // SyncThreshold(50ms) 是同步门限，不可作呈现偏移。LINGFAN_SYNC_LEAD_MS 仅作为叠加微调（默认 0，
        // 作用于正确的「呈现延迟」变量，而非音频时钟）。
        double manualLeadMs = 0.0;
        string? leadEnv = System.Environment.GetEnvironmentVariable("LINGFAN_SYNC_LEAD_MS");
        if (int.TryParse(leadEnv, out int leadMs) && leadMs > 0)
            manualLeadMs = leadMs;
        _manualLeadOffset = TimeSpan.FromMilliseconds(manualLeadMs);
        _synchronizer.PresentationLatency = _renderer.PresentationLatency + _manualLeadOffset;
        _logger = logger;
        _framePool = framePool;
        _processors = processors;
        _processorReset = processorReset;
        _videoFrameSink = videoFrameSink;
    }

    /// <summary>
    /// 归还帧到池（若池可用）或 Dispose。
    /// </summary>
    private void ReturnFrame(VideoFrame frame)
    {
        // 泄漏对账（Trace 级）：ReturnFrame 调用计数。帧资源泄漏定位用——
        // 若 [RET-COUNT] 与已呈数同步增长而 [AHB-LEAK] live 仍涨，则断点在池 reset 之后（池未执行 reset）。
        int ret = System.Threading.Interlocked.Increment(ref _returnCount);
        if ((ret % 128) == 1)
            _logger.LogTrace(
                "[RET-COUNT] ReturnFrame 第 {N} 次 res={Res} 池三分支(disp/full/enq)={D}/{F}/{E}",
                ret, frame.Resource?.GetType().Name ?? "null",
                System.Threading.Volatile.Read(ref LingFan.Media.Core.FramePool<VideoFrame>._retDisposedBranch),
                System.Threading.Volatile.Read(ref LingFan.Media.Core.FramePool<VideoFrame>._retFullBranch),
                System.Threading.Volatile.Read(ref LingFan.Media.Core.FramePool<VideoFrame>._retEnqueueBranch));
        if (_framePool != null)
            _framePool.Return(frame);
        else
            frame.Dispose();
    }

    // 泄漏对账计数（ReturnFrame 调用次数）。
    private int _returnCount;

    /// <summary>管线是否运行。</summary>
    public bool IsRunning => _isRunning;

    /// <summary>当前帧队列长度。</summary>
    public int FrameQueueSize => _frameQueue.Count;

    /// <summary>累计丢帧数。</summary>
    public long DroppedFrames => Interlocked.Read(ref _droppedFrames);

    /// <summary>内部管线任务（供 DisposeAsync join）。</summary>
    internal Task? PipelineTask => _pipelineTask;

    /// <summary>
    /// 重播（Ended->Playing）：<see cref="BufferManager.ResetQueues"/> 在流末 EOF 后
    /// <c>StartAsync</c> 会<b>重建全新的包通道实例</b>以恢复可写状态，而本管线在 OpenAsync 构造时
    /// 按值捕获了旧通道引用。若不重指向新通道，重播时解码循环会从已 <c>Complete()</c> 的旧通道
    /// 一上来就读到 <see cref="ChannelClosedException"/> -> 排空 0 帧 -> 立即收尾 -> 二次播放呈现 0 帧。
    /// <see cref="MediaPlayer.SeekAsync"/> 在 <c>BufferManager.StartAsync</c> 之后调用本方法把引用重新指向新通道；
    /// 由于重播的 <c>Start()</c> 会重启解码循环（旧循环已在首播 EOF 时 break），新循环读到新通道即可正常取包。
    /// 非 EOF 重播（播放中 Seek）下 <c>ResetQueues</c> 不触发，本方法重指向的是同一实例，幂等无害。
    /// </summary>
    internal void SetPacketQueue(Channel<MediaPacket> queue) => _packetQueue = queue;

    /// <summary>
    /// 自然播放完成事件。当管线因"流末耗尽"（包源关闭、所有帧已呈现）正常退出时触发；
    /// 由 <c>Stop</c>/<c>Dispose</c> 取消退出时不触发。
    /// <see cref="MediaPipelineHost"/> 聚合 video/audio 两条管线的 <see cref="Completed"/> 为
    /// <c>PlaybackCompleted</c>，最终驱动播放器转 <see cref="MediaState.Ended"/>。
    /// </summary>
    public event EventHandler? Completed;

    /// <summary>
    /// 管线故障事件：解码/呈现循环因异常（非取消）退出时触发，参数为原始异常。
    /// 故障退出与流末自然耗尽严格区分——故障不置自然完成标志、不触发 <see cref="Completed"/>，
    /// 由消费方（MediaPipelineHost -> MediaPlayer）上报错误并收敛状态，不得伪装成播放完毕。
    /// </summary>
    public event EventHandler<Exception>? Faulted;

}
