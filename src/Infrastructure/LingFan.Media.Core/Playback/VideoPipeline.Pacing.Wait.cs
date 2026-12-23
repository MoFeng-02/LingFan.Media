using System;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

// VideoPipeline 的节流与日志段（WaitUntilDue/LogPacingIfDue），部分类，由 VideoPipeline.Pacing.cs 按职责拆分，编译期等价。
public sealed partial class VideoPipeline
{
    /// <summary>
    /// 同步精确等待直到视频帧到达呈现时刻（<c>frameTimestamp - PresentationLatency</c>）。
    /// 仅在 LongRunning 专用实时线程上调用（热路径零 await，无续体调度延迟）。
    /// </summary>
    /// <remarks>
    /// <para>进入时把「due 点」一次性换算为<b>绝对墙钟截止时刻</b>（音频主时钟 约等于 1x 实时），睡眠
    /// 分段（单片 小于等于16ms，逐轮减半收细醒点）与尾部自旋都以该截止时刻收口——主时钟的窗内摆动、
    /// 记账步进回跳不扰动醒点（master 读数仅保留给停摆看门狗）。每次调用以进入时刻的
    /// master 重新换算截止时刻，master 的长期速率仍主导呈现节拍（音画同步不变）。</para>
    /// <para>停摆看门狗为<b>跨调用锚点</b>：master 推进 大于等于 墙钟 50% 视为健康（重锚；从停摆恢复
    /// 时复位降级标志），推进 &lt; 墙钟 10% 且跨调用累计等待超过宽限期（首判 500ms，确认后
    /// 50ms）判定停摆，立即返回交由 Wait 分支限速出帧——宁可轻微不同步也绝不冻结。</para>
    /// <para>与 <see cref="Synchronizer.CheckVideoFrame"/> 使用同一主时钟源与同一阈值，判据一致。</para>
    /// </remarks>
    private void WaitUntilDue(TimeSpan frameTimestamp, CancellationToken ct = default)
    {
        const double tailMs = 1.5;
        // 呈现目标 = frameTimestamp - 真实上屏延迟：帧在 audioClock 到达 PTS 前「本延迟」时刻调用 Present，
        // 像素恰在 PTS 时可见（vsync）。用 SyncThreshold(50ms) 当提前量会让视频系统性提前。
        var threshold = _synchronizer.PresentationLatency;
        long targetQpc = 0;

        // 绝对墙钟截止时刻：进入时一次性换算（100ns ticks）。remaining 小于等于 0（帧已过期，如停摆降级、
        // 追帧）-> 截止时刻取当前时刻，自旋立即退出，本帧即时呈现。
        long nowQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        double remainingAtEntry = (frameTimestamp - threshold - _synchronizer.GetCurrentMasterTime()).TotalMilliseconds;
        long dueWallQpc = nowQpc + StopwatchTime.FromMilliseconds(Math.Max(remainingAtEntry, 0));

        // 停摆看门狗锚点：首次调用建立，之后跨调用累计（见方法 remarks）。
        if (!_stallWatchAnchored)
        {
            _stallWatchAnchored = true;
            _stallWatchQpc = nowQpc;
            _stallWatchMaster = _synchronizer.GetCurrentMasterTime();
        }

        // 分段睡眠：醒点误差 = 末段睡眠的调度抖动（单片 小于等于16ms），远小于整段长睡的抖动。
        int segmentMs = 16;
        while (true)
        {
            if (ct.IsCancellationRequested) return;
            nowQpc = System.Diagnostics.Stopwatch.GetTimestamp();
            double wallRemainingMs = StopwatchTime.ToMilliseconds(dueWallQpc - nowQpc);
            if (wallRemainingMs <= tailMs)
            {
                // 尾部自旋收口目标 = 绝对墙钟截止时刻（进入时定格）：master 的窗内摆动不推迟醒点。
                targetQpc = dueWallQpc;
                break;
            }

            var master = _synchronizer.GetCurrentMasterTime();
            double waitedMs = System.Diagnostics.Stopwatch.GetElapsedTime(_stallWatchQpc).TotalMilliseconds;
            double advancedMs = (master - _stallWatchMaster).TotalMilliseconds;

            if (!_masterClockEverAdvanced)
            {
                if (advancedMs >= 1.0)
                {
                    // 起播瞬态结束：主时钟首次观测到推进（音频设备起跑），回到正常 PTS 同步。
                    _masterClockEverAdvanced = true;
                    _stallWatchQpc = nowQpc;
                    _stallWatchMaster = master;
                    if (waitedMs > 100.0)
                        _logger.LogInformation(
                            "[SYNC] 主时钟起跑（起播保持 {HeldMs:F0}ms），呈现回到 PTS 同步。", waitedMs);
                    // 保持期的旧截止时刻已失效（按冻结 master 换算），按当前 master 重算后正常等待。
                    dueWallQpc = nowQpc + StopwatchTime.FromMilliseconds(Math.Max((frameTimestamp - threshold - master).TotalMilliseconds, tailMs));
                    continue;
                }

                if (_firstFramePresented && !_masterClockStalled)
                {
                    // 起播保持：门控放行后音频设备仍在启动（设计内时序，master 冻结 不等于 停摆）。
                    // 首帧海报【不】参与保持（其 Wait 时 _firstFramePresented 尚未置位，直接走
                    // 正常等待立即上屏）——WaitForFirstFramePresentedAsync 才能及时返回，窗口不黑屏。
                    // 音频启动失败且时钟无任何推进时由保持预算兜底降级，保底出帧。
                    if (waitedMs > StartupClockHoldTimeoutMs)
                    {
                        _masterClockStalled = true;
                        _logger.LogWarning(
                            "[SYNC] 起播保持超时：{Waited:F0}ms 内主时钟无推进（master={Master}），降级按宽限期出帧。",
                            waitedMs, master);
                        _stallWatchQpc = System.Diagnostics.Stopwatch.GetTimestamp();
                        _stallWatchMaster = master;
                        return;   // 立即呈现（进入 50ms 降级节拍）
                    }
                    double remainingNowMs = (frameTimestamp - threshold - master).TotalMilliseconds;
                    if (remainingNowMs <= tailMs)
                    {
                        targetQpc = nowQpc;
                        break;
                    }
                    dueWallQpc = nowQpc + StopwatchTime.FromMilliseconds(remainingNowMs);
                    Thread.Sleep(segmentMs);
                    segmentMs = Math.Max(1, segmentMs / 2);
                    continue;
                }
                // 已因保持超时进入降级（时钟始终未起跑）：落入下方既有停摆逻辑按 50ms 限速。
            }

            if (advancedMs < 0)
            {
                // master 回跳 = 时间线重建（音频管线重启/定位复位 后重锚点、Seek）的合法形态，
                // 不是停摆：重锚累计，避免跨调用等待把合法跳变误判为停摆。
                _stallWatchQpc = nowQpc;
                _stallWatchMaster = master;
            }
            else
            {
                // 健康/恢复判定：master 以接近实时的速率推进（大于等于墙钟 50%）-> 重锚；从停摆恢复时
                // 复位降级标志，回到正常同步等待。
                if (advancedMs * 2 >= waitedMs)
                {
                    _stallWatchQpc = nowQpc;
                    _stallWatchMaster = master;
                    if (_masterClockStalled)
                    {
                        _masterClockStalled = false;
                        _logger.LogInformation("[SYNC] 主时钟已恢复推进，同步等待回到正常模式。");
                    }
                }
                else if (waitedMs > (_masterClockStalled ? 50.0 : 500.0) && advancedMs * 10 < waitedMs)
                {
                    // 停摆判定（速率）：master 推进 < 墙钟 x 10%（对冻结/半冻结/极慢一律触发）。
                    if (!_masterClockStalled)
                    {
                        _masterClockStalled = true;
                        _logger.LogWarning(
                            "[SYNC] 主时钟停摆：等待 {Waited:F0}ms 内主时钟仅前进 {Advanced:F1}ms（master={Master}），" +
                            "放弃等待直接呈现帧 PTS={Pts}，避免画面永久冻结。后续帧改用 50ms 宽限期降级出帧。",
                            waitedMs, advancedMs, master, frameTimestamp);
                    }
                    // 重锚：已在停摆降级态，后续调用以 50ms 宽限期重新累计，维持限速出帧节拍。
                    _stallWatchQpc = System.Diagnostics.Stopwatch.GetTimestamp();
                    _stallWatchMaster = master;
                    return;   // 立即呈现（跳过尾部自旋收口）
                }
            }

            // 分段睡眠（按墙钟截止时刻预算）：同时不超过停摆宽限期余量，保证看门狗有机会触发
            // （master 停摆时墙钟截止时刻可能仍远，若无余量上限将整段睡穿宽限期）。
            double graceMs = _masterClockStalled ? 50.0 : 500.0;
            double graceRemainingMs = Math.Max(graceMs - waitedMs, 1.0);
            double sleepBudget = Math.Min(wallRemainingMs - tailMs, Math.Min(graceRemainingMs, segmentMs));
            segmentMs = Math.Max(1, segmentMs / 2);
            Thread.Sleep((int)Math.Ceiling(sleepBudget));
        }

        // 尾部：自旋到绝对墙钟截止时刻（deadline 恒会到来，无死自旋风险），零跨线程时钟读取。
        while (System.Diagnostics.Stopwatch.GetTimestamp() < targetQpc)
        {
            if (ct.IsCancellationRequested) return;
            System.Threading.Thread.SpinWait(10);
        }

        // 等待过调探针：醒来时已越过墙钟截止时刻超过阈值 说明呈现线程被抢占（GL 桥/解码/合成器
        // 争抢大核）或睡眠过冲——这是"间隔峰值/迟到帧"的最后一块无观测盲区（errMs 大但
        // sink/队空/GC 均干净的唯一剩余解释）。限频 3s；过调样本用于评估呈现线程优先级与调度配置。
        double overshootMs = System.Diagnostics.Stopwatch.GetElapsedTime(targetQpc).TotalMilliseconds;
        if (overshootMs > WaitOvershootLogThresholdMs &&
            System.Diagnostics.Stopwatch.GetElapsedTime(Volatile.Read(ref _lastOvershootLogQpc)).TotalMilliseconds > 3000)
        {
            Volatile.Write(ref _lastOvershootLogQpc, System.Diagnostics.Stopwatch.GetTimestamp());
            _logger.LogWarning(
                "[SYNC] 等待过调 {OvershootMs:F1}ms PTS={Pts:g} —— 呈现线程被抢占或睡眠过冲，该帧将迟到同量级",
                overshootMs, frameTimestamp);
        }
    }

    /// <summary>
    /// 时间兜底输出节奏报告（仅诊断路径调用）。
    /// </summary>
    /// <remarks>
    /// 画面冻结时所有帧都走 Wait / Drop，<c>OnPresent</c> 不被调用，按次数触发的报告永不出现。
    /// 恰恰是这种时刻的现场最关键，故 Wait / Drop 分支轮询本方法强制出报告。
    /// </remarks>
    private void LogPacingIfDue()
    {
        string? report = PacingDiagnostics.Present.PollReport();
        if (report == null)
            return;

        _logger.LogInformation("[PACING] {Report}", report);
        _logger.LogInformation("[CLOCK] {Snapshot}", PacingDiagnostics.Clock.Snapshot());
    }
}
