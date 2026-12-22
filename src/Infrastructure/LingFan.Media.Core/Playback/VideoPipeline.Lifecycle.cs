using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// VideoPipeline 的生命周期分部：Start/Pause/Stop/FinishAtDuration 与 Dispose 族。
/// 字段与其余成员在主文件 VideoPipeline.cs 与各分部文件。
/// </summary>
public sealed partial class VideoPipeline
{
    /// <summary>
    /// 启动或恢复管线。
    /// 首次播放时启动管线线程，恢复播放时解除暂停阻塞。
    /// </summary>
    public void Start() => StartCore(resetStartupGates: true);

    /// <summary>
    /// 启动消费循环（呈现循环 + 解码循环）。
    /// </summary>
    /// <param name="resetStartupGates">
    /// 是否复位起播门控（音频就绪信号、首帧门控、首帧上屏信号）。全新播放与重播必须复位；
    /// 定位后的重启不复位——门控在播放中已经放行，重新关上会让画面空等音频就绪数秒。
    /// </param>
    /// <remarks>幂等：循环仍在运行时只解除暂停，不重复创建线程。</remarks>
    private void StartCore(bool resetStartupGates)
    {
        // 两条消费循环都存活才算「已在运行」。只有呈现循环存活时不能整体早退：那时解码循环
        // 已退出、帧队列不会再被填充，整体早退会让管线永久停在零帧；也不能重拉呈现循环，
        // 帧队列以单读模式创建，第二条呈现线程会破坏该契约。
        if (_isRunning && _decodeLoopAlive)
        {
            _isPaused = false;
            return;
        }

        if (_isRunning)
        {
            RestartDecodeLoopOnly();
            return;
        }

        _isRunning = true;
        _isPaused = false;
        if (resetStartupGates)
        {
            // 首帧门控复位（仅全新启动/重播路径）：恢复暂停时上方已早退，门控保持已开启不受影响。
            _audioReadySignaled = false;
            _audioGateOpened = false;
            // 首帧上屏信号复位：每次全新启动/重播重建 TCS（TCS 不可重置），
            // 供 MediaPipelineHost 在启动音频前等待「视频首帧已真正上屏」。
            _firstFramePresented = false;
            _firstFramePresentedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _decodeDone = false;
        _eosReached = false;
        _finalePending = false;
        // 故障标志随每轮启动复位：上一轮的故障不得让新一轮直接拒绝消费。
        _faulted = false;
        // 重播正确性：若本次 Start 是从自然排干(Ended)态重启，必须清零自然完成标志，
        // 否则残留 true 会在后续 Stop/Dispose 的 finally 中误触发 Completed -> 错误发出 Ended。
        _completedNaturally = false;
        // 停止意图随新一轮启动清零：上一轮的 Stop 不得压制本轮的自然完成。
        lock (_finaleStateLock)
        {
            _stopRequested = false;
        }

        // A/V 同步诊断：每轮开播重置计数，重新抓取起始帧偏移（重播/恢复也重置）。
        _presentCount = 0;
        _lastSyncDiagTicks = 0;
        _dropDiagCount = 3;
        // 主时钟快照计数复位（[SYNC] 快照）
        _presentedCount = 0;
        _presentedInWindow = 0;
        _pacingSnapshotQpc = 0;
        _presentMsAccum = 0;
        _lastPresentMs = 0;
        _masterClockStalled = false;
        // 起播保持按次启动重建：首播与重播统一「等主时钟起跑再推进」，消除重播音频设备
        // 重启窗口的同款前导-冻结。停摆看门狗锚点必须一并重锚——跨次启动的旧锚点会让
        // waitedMs 携带上一轮的累计值，保持预算在重播第一帧就误超时直落降级。
        _masterClockEverAdvanced = false;
        _stallWatchAnchored = false;
        _stallWatchQpc = 0;
        _stallWatchMaster = default;

        // 重新创建 CTS（如果旧的已取消）
        if (_cts.IsCancellationRequested)
        {
            _cts = new CancellationTokenSource();
        }

        // 新运行代号：上一轮循环（若还有未收尾的线程）从此不再被视为当前这一轮。
        Interlocked.Increment(ref _runId);
        // 本次整体启动会自建解码循环，任何仍在等待的重建链都必须作废：
        // 否则它稍后也会启动一条解码循环，同一轮出现两条解码线程。
        Interlocked.Increment(ref _decodeRestartId);
        _decodeRestarting = false;

        // 双线程解耦：解码生产者 + 呈现消费者。两者经 FrameQueue 通信，解码延迟不阻塞呈现节拍。
        // 呈现消费者用 LongRunning 专用实时线程：避免 async 续体被线程池调度延迟（正负 50ms 抖动脉冲），
        // 且线程全程保持 Highest 优先级（不被 OS 抢占）。解码生产者保持 Task.Run（缓冲生产者，延迟不影响呈现节拍）。
        _pipelineTask = StartPresentLoop();
        _decodeLoopAlive = true;
        _decodeTask = StartDecodeLoop();
        StartFreezeWatchdog();
    }

    /// <summary>启动呈现循环并把它计入在途循环计数（循环退出时递减）。</summary>
    private Task StartPresentLoop()
    {
        Interlocked.Increment(ref _activeLoopCount);
        try
        {
            return Task.Factory.StartNew(() =>
            {
                try { PipelineLoop(); }
                finally { Interlocked.Decrement(ref _activeLoopCount); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch
        {
            Interlocked.Decrement(ref _activeLoopCount);
            throw;
        }
    }

    /// <summary>启动解码循环并把它计入在途循环计数（循环退出时递减）。</summary>
    private Task StartDecodeLoop()
    {
        Interlocked.Increment(ref _activeLoopCount);
        try
        {
            return Task.Run(async () =>
            {
                try { await DecodeLoop().ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref _activeLoopCount); }
            });
        }
        catch
        {
            Interlocked.Decrement(ref _activeLoopCount);
            throw;
        }
    }

    /// <summary>
    /// 放行呈现循环的首帧门控。由 <see cref="MediaPipelineHost.StartAsync(CancellationToken)"/> 在视频预滚动后、
    /// **音频管线启动前**调用（首帧在主时钟 约等于0 的起跑瞬态同刻呈现，与音频无缝对齐）；
    /// 放行后主时钟仍冻结的窗口由 <see cref="WaitUntilDue"/> 的起播保持兜住。
    /// </summary>
    /// <remarks>
    /// 无音频轨时也必须调用（否则呈现线程会空等到 <see cref="AudioGateTimeoutMs"/> 兜底超时）。
    /// 幂等：重复调用无副作用；<see cref="Start"/> 会在下一轮全新启动时复位。
    /// </remarks>
    public void SignalAudioReady() => _audioReadySignaled = true;

    /// <summary>
    /// 暂停管线（阻塞读取）。
    /// </summary>
    public void Pause()
    {
        _isPaused = true;
    }

    /// <summary>
    /// 停止管线并清空队列。
    /// 只调 cts.Cancel（fire-and-forget，不等待线程退出）。
    /// </summary>
    public void Stop()
    {
        lock (_finaleStateLock)
        {
            // 停止意图先于取消/关队列登记：呈现循环可能已通过本轮取消检查，随后看到
            // Stop 关闭的帧队列而把「队空+已关闭」误判为自然完成。Completed 触发在
            // 同一把锁内校验本标志，停止与自然完成的判定就此原子化。
            _stopRequested = true;
            _isRunning = false;
            _isPaused = false;
        }
        // 作废尚在等待旧解码循环收尾的重建链：停止之后不得再由它拉起新的解码循环。
        Interlocked.Increment(ref _decodeRestartId);
        _decodeRestarting = false;
        _cts.Cancel();
        // 解码循环可能在取消生效前已从包通道读到「通道关闭」并进入 EOS 排空分支——
        // 排空的 EnqueueAsync 不响应取消（通道关闭后写入立即返回），会持续入队直到解码器排干。
        // 显式关闭帧队列使排空入队立即抛 ChannelClosedException 中断（排空 catch 已兜底），
        // 保证解码循环及时退出；呈现循环按「队空 + decodeDone」自然收尾并触发 Completed。
        _frameQueue.Complete();
    }

    /// <summary>
    /// 时长收尾（由 <see cref="MediaPipelineHost"/> 的时长门控在宽限期到期时调用）：
    /// 主时钟已到达媒体时长、音频已自然收尾，而视频解码仍未追完（超实时解码能力的软解素材）。
    /// 停止两条消费循环并按「自然完成」收尾——剩余未解码内容对应的呈现计为放弃，
    /// 播放按时结束（Ended）而不是拖延数倍时长。与 <see cref="Stop"/> 的区别：
    /// Stop 是用户主动停止（不触发 Completed），本方法是播放时间线意义上的自然结束。
    /// </summary>
    /// <remarks>
    /// 线程安全：可在线程池定时器回调上调用。收尾走与流末排干相同的标志与事件路径
    /// （_completedNaturally -> finally 触发 Completed），受运行代号保护——若调用瞬间
    /// 恰逢 seek 复位/新一轮启动，旧代号不匹配则本次收尾自动作废，不污染新一轮。
    /// 帧队列立即 Complete：呈现循环排空队内残留帧（末帧覆盖规则保证不丢已过判定窗口的帧）后退出。
    /// </remarks>
    public void FinishAtDuration()
    {
        lock (_finaleStateLock)
        {
            if (_finalePending || !_isRunning)
                return;
            _finalePending = true;
        }

        _logger.LogInformation(
            "[VIDEO-EOS] 时长收尾：主时钟已到媒体时长而解码未追完，按自然完成收尾（已呈={Presented} 累计丢={Dropped}）",
            _presentedCount, Interlocked.Read(ref _droppedFrames));

        // 只发「收尾意图」，不动运行状态：呈现循环在自己的循环体内执行收尾
        // （清残留帧->置自然完成标志->退出->finally 触发 Completed），与流末排干同路径。
        // 不在此取消 CTS/关队列：那会让呈现循环走取消分支而吞掉自然完成事件。
    }

    // 时长收尾意图标志与互斥（FinishAtDuration 可被定时器重复调用，只受理一次）。
    private volatile bool _finalePending;
    private readonly object _finaleStateLock = new();
    // 用户停止/释放意图（受 _finaleStateLock 保护）：置位后本轮不得再触发 Completed。
    // 新一轮启动（StartCore）与定位复位（ResetForSeekAsync）清零。
    private bool _stopRequested;

    /// <summary>
    /// 释放管线资源（解码锁和 CTS）。
    /// </summary>
    /// <remarks>
    /// <para>必须在管线线程退出后调用。DisposeAsync 路径在 Step_StopPipelinesAsync join 后调用。</para>
    /// <para>同步 Dispose 路径在 Stop() 后调用——若线程仍在运行，SemaphoreSlim.Dispose 可能
    /// 与正在进行的 WaitAsync/Release 并发，但不会导致未处理异常（管线 catch 已兜底）。</para>
    /// </remarks>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _disposing = true;

        // 释放信号量前确保管线线程已退出，避免 SemaphoreSlim.Dispose 与并发 WaitAsync/Release 的未定义行为
        if (EnsureThreadStopped())
        {
            _decodeLock.Dispose();
            _cts.Dispose();
        }
        else
        {
            // join 超时：线程可能仍在 WaitAsync/Release/原生解码内，释放锁/CTS 会与在途操作竞态
            // （ObjectDisposedException/未定义行为）。有意保留不释放（超时即有意泄漏），
            // 与后端 NativeCallGate「超时不释放」同哲学；进程退出时由 OS 回收。
            _logger.LogWarning("视频管线线程 join 超时，有意保留解码锁与 CTS 不释放，避免与在途操作竞态");
        }
    }

    /// <summary>
    /// 释放解码锁前停止并 join 管线线程。
    /// 仅当当前不在管线线程自身上调用时才等待，避免自死锁。
    /// 正常流程（MediaPlayer 已先 join）下任务已完成，Wait 立即返回，无阻塞。
    /// </summary>
    /// <returns>true = 管线线程已全部退出（或无线程可等）；false = 等待超时，线程可能仍在途。</returns>
    private bool EnsureThreadStopped()
    {
        if (_pipelineTask is null && _decodeTask is null)
            return true;
        // 防御：若在任一管线线程自身上调用则无法等待其退出（理论上不会发生）——按未退出处理。
        if (_pipelineTask != null && Task.CurrentId == _pipelineTask.Id) return false;
        if (_decodeTask != null && Task.CurrentId == _decodeTask.Id) return false;

        lock (_finaleStateLock)
        {
            _stopRequested = true;
        }
        _isRunning = false;
        _isPaused = false;
        Interlocked.Increment(ref _decodeRestartId);
        _decodeRestarting = false;
        _cts.Cancel();

        var tasks = new List<Task>(2);
        if (_pipelineTask != null) tasks.Add(_pipelineTask);
        if (_decodeTask != null) tasks.Add(_decodeTask);
        try
        {
            return Task.WaitAll(tasks.ToArray(), TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "视频管线线程 join 异常");
            // WaitAll 抛异常说明任务已全部完成（故障/取消亦属退出）。
            return tasks.TrueForAll(t => t.IsCompleted);
        }
    }

    /// <summary>
    /// 异步释放管线资源。优先使用（MediaPlayer.DisposeAsync 在线程 join 后调用）。
    /// </summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// 解析前向解码缓冲深度（<c>LINGFAN_VIDEO_AHEAD</c>），默认 6 帧。
    /// </summary>
    private static int ParseTargetDepth()
    {
        var raw = Environment.GetEnvironmentVariable("LINGFAN_VIDEO_AHEAD");
        return int.TryParse(raw, out var v) && v is >= 1 and <= 30 ? v : 6;
    }
}
