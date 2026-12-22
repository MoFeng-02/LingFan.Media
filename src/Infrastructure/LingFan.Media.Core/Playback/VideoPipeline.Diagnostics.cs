using System;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// VideoPipeline 的诊断与启动等待分部：冻结看门狗、心跳快照，
/// 以及 WaitForPrerollAsync / WaitForFirstFramePresentedAsync 启动编排等待点。
/// 统计与看门狗字段在本文件（随其消费方法就近），生命周期编排在 VideoPipeline.Lifecycle.cs。
/// </summary>
public sealed partial class VideoPipeline
{
    /// <summary>启动冻结看门狗（独立诊断线程）：每 2s 打一条管线心跳快照，管线卡死时仍持续输出。</summary>
    private void StartFreezeWatchdog()
    {
        // 判「同一代看门狗是否在跑」：存活标记与令牌源必须同时匹配才早退。
        // 按引用非空早退会让取消退出后的重建永久失效；只按任务未完成早退则会在
        // 首次 await 之后恒判为已完成（外层包装任务），导致每次启动多起一条循环。
        var cts = _cts;
        if (_freezeWatchdogRunning && ReferenceEquals(_freezeWatchdogCts, cts))
            return;
        _freezeWatchdogCts = cts;
        _freezeWatchdogRunning = true;
        _loopHeartbeatQpc = _sinkEnterQpc = _sinkExitQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        _decodeHeartbeatQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        _decodePhase = 0;
        _pipelinePhase = 0;
        CancellationToken ct = cts.Token;
        _freezeWatchdogTask = Task.Factory.StartNew(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(2000, ct).ConfigureAwait(false);
                    double loopIdleSec = System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _loopHeartbeatQpc)).TotalSeconds;
                    double sinkIdleSec = System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _sinkExitQpc)).TotalSeconds;
                    double decodeIdleSec = System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _decodeHeartbeatQpc)).TotalSeconds;
                    // 呈/解线程存活状态：心跳停更既可能是卡死也可能是线程已自然退出（EOS 收尾），
                    // 不加此列会把「已退出」误诊为「死锁」。
                    string alive = $"呈线程={(IsRunning ? "运行" : "已退出")} 解线程={(_decodeTask?.IsCompleted == true ? "已退出" : "运行")}";
                    // 异常升级：任一心跳停更超 1s（且对应线程仍标注运行中）时以 Warning 级输出，
                    // 使「卡死在某个不打日志的调用里」的场景在默认日志级别下可见；
                    // 正常心跳保持 Trace 级，不产生常态噪声。
                    bool loopStalled = loopIdleSec > 1.0 && IsRunning;
                    bool decodeStalled = decodeIdleSec > 1.0 && _decodeTask?.IsCompleted == false;
                    string message =
                        $"[FREEZE] 循环心跳={loopIdleSec:F2}s前 解码心跳={decodeIdleSec:F2}s前 master={_synchronizer.GetCurrentMasterTime():g} 队列={_frameQueue.Count} 已呈={_presentedCount} " +
                        $"sinkInFlight={Volatile.Read(ref _sinkInFlight)} sink末次返回={sinkIdleSec:F2}s前 阶段(呈/解)={_pipelinePhase}/{_decodePhase} {alive}";
                    if (loopStalled || decodeStalled)
                        _logger.LogWarning(message);
                    else
                        _logger.LogTrace("{Message}", message);

                    // [SYNC] 节拍快照：输出呈现线程发布的窗口统计。日志写入在本（看门狗）线程
                    // 执行，呈现线程零 I/O；写入耗时自测量随下一条快照输出——若单次写入达
                    // 数十 ms，即证实"诊断日志自身制造迟到帧"的通道成本。
                    var stats = Volatile.Read(ref _publishedPacingStats);
                    if (stats is not null && stats.PublishedQpc != Volatile.Read(ref _lastEmittedStatsQpc))
                    {
                        Volatile.Write(ref _lastEmittedStatsQpc, stats.PublishedQpc);
                        long writeStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        _logger.LogInformation(
                            "[SYNC] 快照 master={Master:g} 队列={Queue} 已呈={Presented} 累计丢={Dropped} " +
                            "窗口帧数={Window} 呈现均耗时={AvgMs:F1}ms 上帧={LastMs:F1}ms " +
                            "间隔均值={IvAvg:F1}ms/峰值={IvMax:F1}ms 迟到={Late}帧(峰值{LateMax:F1}ms) " +
                            "队空等待={QeWait:F1}ms GC={Gc} 时钟比={ClockRatio:F3} " +
                            "PTS间距={PtsAvg:F1}ms/峰{PtsMax:F1}ms 快照写入={WriteMs:F1}ms",
                            _synchronizer.GetCurrentMasterTime(), _frameQueue.Count,
                            _presentedCount, Interlocked.Read(ref _droppedFrames),
                            stats.WindowFrames, stats.AvgPresentMs, stats.LastPresentMs,
                            stats.AvgIntervalMs, stats.MaxIntervalMs, stats.LateFrames, stats.LateMaxMs,
                            stats.QueueEmptyWaitMs, stats.GcDelta, stats.MasterClockRatio,
                            stats.PtsSpacingAvgMs, stats.PtsSpacingMaxMs,
                            _lastSnapshotWriteMs);
                        _lastSnapshotWriteMs = System.Diagnostics.Stopwatch.GetElapsedTime(writeStart).TotalMilliseconds;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 停止/释放时正常退出。
            }
            finally
            {
                // 只清自己这一代的标记：取消换代后新一轮看门狗已接管，
                // 旧循环收尾不得把新一轮的存活标记抹掉。
                if (ReferenceEquals(_freezeWatchdogCts, cts))
                    _freezeWatchdogRunning = false;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
    }

    /// <summary>
    /// 等待视频帧队列预滚动到 <see cref="VideoPrerollFrames"/> 帧（或超时/解码结束）。
    /// 由 <see cref="MediaPipelineHost.StartAsync(CancellationToken)"/> 在 <see cref="Start"/> 之后、**启动音频设备之前** await，
    /// 使主时钟（取自音频播放游标）在视频已有帧可呈现后才起跑。
    /// </summary>
    /// <remarks>
    /// <para>这是「重播先卡一下」的解决点：重播时 demuxer 重定位 + 解码器 Reset 需较长时间，
    /// 若音频先起跑，这段空窗会被计入播放时间线，导致开头帧被判 Drop、画面停在上次末帧后突跳。
    /// 把等待前移到音频启动前，该开销就落在「点击播放到出声」之间，用户感知为正常起播延迟而非卡顿。</para>
    /// <para>首播路径下 <c>BufferManager</c> 已在 <c>OpenAsync</c> 阶段暖好包队列，本方法通常在
    /// 一两个轮询周期内立即返回，无回归。</para>
    /// <para>三条提前返回路径确保绝不卡死播放：取消、解码已结束（极短流/无帧）、超时（<see cref="VideoPrerollTimeoutMs"/>）。</para>
    /// </remarks>
    public async Task WaitForPrerollAsync(CancellationToken cancellationToken = default)
    {
        if (!_isRunning)
            return;

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            if (cancellationToken.IsCancellationRequested || _cts.IsCancellationRequested)
                return;
            if (_frameQueue.Count >= VideoPrerollFrames)
                return;
            // 解码生产者已收尾（流极短或异常）：再等也不会有帧，立即放行。
            if (_decodeDone || _frameQueue.IsCompleted)
                return;
            if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds > VideoPrerollTimeoutMs)
            {
                _logger.LogWarning(
                    "视频预滚动等待超时（{Timeout}ms，队列仅 {Count} 帧），继续启动音频以免阻塞播放。",
                    VideoPrerollTimeoutMs, _frameQueue.Count);
                return;
            }

            try
            {
                await Task.Delay(5, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 等待视频首帧真正上屏（<see cref="ProcessFrame"/> 首次 Present 调用返回）。供
    /// <see cref="MediaPipelineHost.StartAsync(CancellationToken)"/> 在启动音频前 await，使音频 WASAPI 出声不早于
    /// 视频首帧上屏（A/V 启动对齐）。带超时兜底，绝不阻塞播放。
    /// </summary>
    /// <remarks>无视频轨（<c>VideoPipeline</c> 为 null）或被提前释放时，调用方判空不会走到这里。</remarks>
    public async Task WaitForFirstFramePresentedAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (_firstFramePresented) return;
        var tcs = _firstFramePresentedTcs;
        if (tcs == null) return;
        try { await Task.WhenAny(tcs.Task, Task.Delay(timeout, cancellationToken)); }
        catch (OperationCanceledException) { }
    }
    // 统计与看门狗字段（呈现/看门狗/解码线程分头读写，各字段注释标注所属线程）：
    // 停摆看门狗、主时钟保持、呈现/PTS 统计、同步诊断节流、冻结看门狗、双线程阶段码。
    // 主时钟停摆降级标志（仅呈现线程读写，无需 volatile）：见 WaitUntilDue 的停摆看门狗。
    // 置位后同步等待改用 50ms 宽限期，避免每帧空等 500ms 把画面压到 2fps；主时钟恢复推进即复位。
    private bool _masterClockStalled;
    // 起播瞬态保持：门控放行后、音频设备起跑前，主时钟（音频游标）设计内冻结——这不是停摆。
    // 保持期内帧截止时刻随当前 master 滑行重算，帧等到 master 追上 PTS 才呈现（首帧海报不前导、
    // 后续帧不提前）；观测到 master 首次真实推进即结束保持，回到 PTS 同步。消除「音频冷启动
    // 窗口被停摆看门狗降级提前出帧 -> 音频起跑后画面冻结追同步」的起播不同步。
    private bool _masterClockEverAdvanced;
    // 保持预算：音频启动失败且时钟无任何回退源时的兜底（超限进入停摆降级保底出帧）。
    // 须大于最慢的音频设备冷启动（含设备激活/格式协商，可达数秒）。
    private const int StartupClockHoldTimeoutMs = 8000;
    // 停摆看门狗跨调用锚点（仅呈现线程读写）：master 推进 大于等于 墙钟 50% 即重锚；长期停滞时
    // 跨调用累计等待，超过宽限期触发降级出帧。
    private long _stallWatchQpc;
    private TimeSpan _stallWatchMaster;
    private bool _stallWatchAnchored;

    // 主时钟可见性（快照日志）：让「主时钟是否 1x 推进」一眼可见，
    // 为同步类问题（含设备 GetPosition 半冻结类异常）提供第一现场证据，取代间接推断。
    private long _pacingSnapshotQpc;
    // 每帧 Present 耗时实测（快照上报均值）：定位呈现侧瓶颈（GC 抢占/渲染慢）的直接证据，
    // 取代间接推断。正常应 <10ms；若 约等于1000ms 级则是呈现线程被抢占（GC 风暴/优先级）。
    private double _lastPresentMs;
    private double _presentMsAccum;
    private int _presentedCount;
    // 快照窗口内的呈现帧数。**必须**独立于 _presentedCount（后者是播放以来累计值）：
    // [SYNC] 快照 的「呈现均耗时」= 窗口内耗时总和 / **窗口内帧数**。
    // 用累计帧数当分母会系统性低估均值，把瓶颈误判到别处。
    private int _presentedInWindow;
    private long _droppedFrames;
    // 首段丢帧诊断：Start() 置 3，Drop 分支前 3 次打印帧 PTS 与 master 对照——
    // 帧时间戳上游退化（恒 0/停滞）vs 时钟源异常的直接判别证据。
    private int _dropDiagCount;
    // 呈现节拍指标（快照上报）：帧间隔与迟到量。呈现节拍抖动（迟到呈现则画面重复一拍）
    // 不进丢帧计数——缺少本组指标时，此类卡顿在 [SYNC] 快照中完全不可见。
    // 仅呈现线程读写（快照日志同线程），无需 Interlocked。
    private long _lastPresentQpc;
    private double _presentIntervalAccum;
    private double _presentIntervalMaxMs;
    private int _latePresentsInWindow;
    private double _lateMaxMs;
    // 迟到判定阈值：超过即计入迟到（自旋收口精度 + 调度抖动的合理余量）。
    private const double LatePresentThresholdMs = 4.0;
    // 呈现段尖峰告警阈值：sink 链单帧超过即限频告警（正常 约等于2ms，告警即定位线索）。
    private const double SinkSpikeLogThresholdMs = 15.0;
    // 等待过调告警阈值：醒点越过墙钟截止时刻超过即限频告警（抢占/睡眠过冲的直接观测）。
    private const double WaitOvershootLogThresholdMs = 15.0;
    private long _lastOvershootLogQpc; // 过调告警节流（呈现线程）

    // 快照发布（呈现线程 -> 看门狗线程）
    // [SYNC] 快照的日志写入（Console/Debug 双 provider -> logcat/调试器）在部分设备上单次
    // 可达数十 ms；周期性落在呈现线程会制造它自己所度量的迟到帧。故窗口统计由呈现线程
    // 发布（纯内存引用替换，零 I/O），由冻结看门狗线程代为输出。
    private sealed record PacingWindowStats(
        int WindowFrames, double AvgPresentMs, double LastPresentMs,
        double AvgIntervalMs, double MaxIntervalMs, int LateFrames, double LateMaxMs,
        double QueueEmptyWaitMs, string GcDelta, double MasterClockRatio,
        double PtsSpacingAvgMs, double PtsSpacingMaxMs, long PublishedQpc);
    private PacingWindowStats? _publishedPacingStats;
    private long _lastEmittedStatsQpc;   // 看门狗线程：上次已输出的统计版本
    private double _lastSnapshotWriteMs; // 看门狗线程：上一次快照日志写入耗时（自测量）
    private double _queueEmptyWaitMsAccum; // 队空等待累积（呈现线程，解码供帧不及的直接观测）
    private long _lastSpikeLogQpc;         // 呈现段尖峰告警节流（呈现线程）
    private int _lastGcGen0, _lastGcGen1, _lastGcGen2; // GC 代际计数基线（呈现线程，窗口差值）
    // 主时钟速率对表：窗口内 master 增量 / 墙钟增量（两者都用精确 Stopwatch 测量）。
    // 比值 约等于1.0 = 音频时钟健康；持续 <1 = 音频记账时钟慢（卡顿出在音频侧）。
    private double _lastPublishMaster;
    private long _lastPublishWallQpc;
    private bool _hasLastPublish;
    // 视频 PTS 间距（呈现线程逐帧统计）：区分「内容帧率/PTS 抖动」与「管线 pacing 问题」——
    // 若 PTS 间距本身 约等于 间隔均值，则呈现完全跟随内容，卡顿源于素材而非管线。
    private TimeSpan _lastPresentPts;
    private bool _hasLastPresentPts;
    private double _ptsSpacingAccum;
    private double _ptsSpacingMaxMs;
    private int _ptsSpacingCount;
    // 呈现提前量的手动微调（LINGFAN_SYNC_LEAD_MS，构造期捕获）。
    // 渲染器的 PresentationLatency 可在运行期自适应更新，每帧叠加本偏移后同步给 Synchronizer。
    private readonly TimeSpan _manualLeadOffset;
    // A/V 同步诊断节流字段（仅 LINGFAN_SYNC_DIAG=1 时读取，生产路径恒 0 不影响任何逻辑）。
    private long _lastSyncDiagTicks;
    private int _presentCount;

    // 冻结看门狗（独立诊断线程）
    // 呈现循环的全部等待点（首帧门控/WaitUntilDue/空队列自旋）均有打卡或自带看门狗；
    // 若整条管线静默（无 [SYNC] 快照、无停摆日志），即卡死在某个不打日志的调用里。
    // 本看门狗在管线线程之外每 2s 输出：循环心跳年龄 / 主时钟 / 队列 / sink 在途深度——
    // 冻结时一眼定位「循环死 vs 时钟死 vs sink 链死」。常开，代价一条日志/2s。
    private Task? _freezeWatchdogTask;
    // 「已有看门狗在跑」的判据：存活标记 + 它绑定的令牌源。
    // 只看任务引用不可靠（包装任务在首个 await 处即完成），只看引用非空也不可靠
    // （取消退出后引用仍在）；带上令牌源是为了取消换代后能立即重建新一轮，
    // 而不必等旧循环自己收尾。
    private volatile bool _freezeWatchdogRunning;
    private CancellationTokenSource? _freezeWatchdogCts;
    private long _loopHeartbeatQpc;
    private long _sinkEnterQpc;
    private long _sinkExitQpc;
    private int _sinkInFlight;

    // 双线程阶段码（冻结看门狗配套）
    // 心跳只证明「线程不在循环入口」，阶段码进一步证明「卡在循环内哪一步」：
    // 两个循环各自的阻塞调用（native 解码 / sink 链 / 帧归还）在心跳停更后由阶段码定位。
    private long _decodeHeartbeatQpc;
    private volatile int _decodePhase;
    private volatile int _pipelinePhase;
    // 解码循环阶段：见 DecodeLoop 各赋值点（1=读包等待 2=解码锁 3=DecodeAsync 4=入队）。
    private const int DecodePhaseReadPacket = 1;
    private const int DecodePhaseLock = 2;
    private const int DecodePhaseDecode = 3;
    private const int DecodePhaseEnqueue = 4;
    // 呈现循环阶段：见 PipelineLoop/ProcessFrameCore/ReturnFrame 各赋值点（1=时钟等待 2=sink 链 3=帧归还）。
    private const int PipelinePhaseWait = 1;
    private const int PipelinePhaseSink = 2;
    private const int PipelinePhaseReturn = 3;
}
