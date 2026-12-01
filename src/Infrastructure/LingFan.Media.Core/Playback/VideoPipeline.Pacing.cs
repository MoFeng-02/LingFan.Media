using System;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

/// <summary>
/// VideoPipeline 的呈现节拍分部：ProcessFrame 同步判定与呈现、WaitUntilDue 等待与过调探针。
/// 字段与生命周期编排在主文件 VideoPipeline.cs。
/// </summary>
public sealed partial class VideoPipeline
{
    private void ProcessFrame(VideoFrame frame)
    {
        // 每帧耗时实测（含 Present + 帧资源归池）：进快照均值
        long presentStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            ProcessFrameCore(frame);
        }
        finally
        {
            _lastPresentMs = System.Diagnostics.Stopwatch.GetElapsedTime(presentStart).TotalMilliseconds;
            _presentMsAccum += _lastPresentMs;
            // 呈现节拍：本次 Present 与上次 Present 的间隔（理想 约等于 内容帧间隔）。
            // 峰值显著偏大 = 存在迟到呈现/短暂停顿，画面节拍不匀的直接证据。
            if (_lastPresentQpc != 0)
            {
                double intervalMs = System.Diagnostics.Stopwatch.GetElapsedTime(_lastPresentQpc, presentStart).TotalMilliseconds;
                _presentIntervalAccum += intervalMs;
                if (intervalMs > _presentIntervalMaxMs)
                    _presentIntervalMaxMs = intervalMs;
            }
            _lastPresentQpc = presentStart;
            _presentedCount++;     // 播放以来累计（快照中「已呈」展示用）
            _presentedInWindow++;  // 本快照窗口内计数（「呈现均耗时」的分母）
        }
    }

    private void ProcessFrameCore(VideoFrame frame)
    {
        // 仅处理「呈现」分支。同步决策（Wait / Drop）已上移到 PipelineLoop 的
        // Peek-then-Dequeue 逻辑：Wait 时帧留队头等待时钟追近，Drop 时取走并归还过期帧。此处被调用即表示队头帧已判定为 Present。
        // 呈现提前量每帧同步：渲染器可在运行期更新 PresentationLatency（如按实测显示刷新率
        // 自适应），每帧取最新值保证 CheckVideoFrame / WaitUntilDue / 呈现误差三者判据一致。
        _synchronizer.PresentationLatency = _renderer.PresentationLatency + _manualLeadOffset;

        // 呈现误差：相对"最早可呈现时刻"(frame.Timestamp - 真实上屏延迟)的偏移。
        // Peek 方案下理想值 约等于 0~2ms（WaitUntilDue 自旋收口精度）；若该值显著 >0
        // 说明帧在队头等到了过期后才被取走呈现（仍被某处阻塞）。
        // 常开统计（成本=两次无锁时钟读）：超阈值计入迟到帧数/峰值，进 [SYNC] 快照——
        // 迟到呈现使画面重复一拍但不进丢帧计数，是"肉眼卡顿而其他指标全绿"时的关键信号。
        // 必须在 ReturnFrame 之前计算：帧归还池后 Timestamp 可能被复用改写。
        var thr = _synchronizer.PresentationLatency;
        var masterNow = _synchronizer.GetCurrentMasterTime();
        double errMs = (masterNow - (frame.Timestamp - thr)).TotalMilliseconds;
        if (errMs > LatePresentThresholdMs)
        {
            _latePresentsInWindow++;
            if (errMs > _lateMaxMs)
                _lateMaxMs = errMs;
        }
        // 视频 PTS 间距逐帧统计：呈现完全跟随内容 PTS——本统计与间隔均值的对照可区分
        // 「内容帧率/PTS 抖动（卡顿源于素材）」与「管线 pacing 问题」。
        if (_hasLastPresentPts)
        {
            double ptsGapMs = (frame.Timestamp - _lastPresentPts).TotalMilliseconds;
            if (ptsGapMs > 0)
            {
                _ptsSpacingAccum += ptsGapMs;
                _ptsSpacingCount++;
                if (ptsGapMs > _ptsSpacingMaxMs)
                    _ptsSpacingMaxMs = ptsGapMs;
            }
        }
        _lastPresentPts = frame.Timestamp;
        _hasLastPresentPts = true;
        if (PacingDiagnostics.Enabled)
        {
            string? report = PacingDiagnostics.Present.OnPresent(frame.Timestamp, _frameQueue.Count, errMs);
            if (report != null)
            {
                _logger.LogInformation("[PACING] {Report}", report);
                _logger.LogInformation("[CLOCK] {Snapshot}", PacingDiagnostics.Clock.Snapshot());
            }
        }

        // A/V 同步诊断（LINGFAN_SYNC_DIAG=1）：**独立于 PacingDiagnostics**，呈现瞬间记录
        // 「视频帧 PTS - 音频主时钟」= 用户实际感知到的音画偏差。delta>0 则 视频领先音频（画面先到）；
        // delta<0 则 视频落后音频（声音先到）。前 8 帧全采以暴露起始偏移；之后每 500ms 采样一次，
        // 观察是否单调增长（时钟速率漂移）或长期恒定约等于某值（固定偏移 = 视频/音频时间线起点不齐，
        // 典型为 MF/MP4 edit list 使视频流 PTS 起点与音频时钟原点错开）。
        // 纯观测：SyncDiagEnabled 恒 false 时整块跳过，且不依赖 PacingDiagnostics.Enabled。
        if (SyncDiagEnabled)
        {
            // masterNow 复用本方法前段呈现误差计算的读取值（同一呈现瞬间，且避免重复声明）。
            double syncDeltaMs = (frame.Timestamp - masterNow).TotalMilliseconds;
            long nowTicks = DateTime.UtcNow.Ticks;
            if (_presentCount < 8 || nowTicks - _lastSyncDiagTicks > 5_000_000L) // 前 8 帧 + 每 500ms
            {
                _logger.LogInformation(
                    "[SYNC] present videoPTS={V:g} audioClock={A:g} delta={D,7:F1}ms queue={Q} pidx={P}",
                    frame.Timestamp, masterNow, syncDeltaMs, _frameQueue.Count, _presentCount);
                _lastSyncDiagTicks = nowTicks;
            }
            _presentCount++;
        }

        try
        {
            // 唯一帧出口（帧契约）：所有帧经注入的 _videoFrameSink（生产路径中恒为非空 lambda，
            // MediaPlayer 注入为 frame => _frameChannel.Emit，内部再扇出到订阅的 Sink——
            // 无头计算 / Skia 软渲染 / D3D11 零拷贝 GPU 呈现三者互斥，由 Sink 内部路由）。
            // 绝不在管线内直接 _renderer.Present(frame)（曾经的 else 兜底分支已删除：它构成第二条
            // 绕开 FrameChannel 扇出的呈现路径，违反「帧路由唯一、绝双路径」原则）。
            // 若 _videoFrameSink 为 null（仅测试/无 UI 且未接 Sink 的调用方），帧在此静默归池、不呈现。
            // 注意：路由决策在 Sink lambda 内完成，不可在此判 _videoFrameSink == null 来决定 D3D11——
            // 那样会让 D3D11 模式（无订阅方，但 lambda 非空）永不调用渲染器，导致视频不显示。
            // 冻结看门狗：sink 链（Emit->OnFrame->PresentFrame->renderer.Present->TryWriteFrame）为同步调用，
            // 在途深度 + 进入时刻暴露该链是否卡死。
            long sinkStart = System.Diagnostics.Stopwatch.GetTimestamp();
            _pipelinePhase = PipelinePhaseSink;
            Interlocked.Exchange(ref _sinkEnterQpc, System.Diagnostics.Stopwatch.GetTimestamp());
            Interlocked.Increment(ref _sinkInFlight);
            try
            {
                _videoFrameSink?.Invoke(frame);
            }
            finally
            {
                Interlocked.Decrement(ref _sinkInFlight);
                Interlocked.Exchange(ref _sinkExitQpc, System.Diagnostics.Stopwatch.GetTimestamp());
            }
            // 呈现段尖峰：sink 链（含渲染器帧间驱动调用与帧资源归还前的导入/退役开销）单帧
            // 超过阈值即限频告警——与队空等待形成归因对照（本线程阻塞 vs 解码供帧不及）。
            double sinkMs = System.Diagnostics.Stopwatch.GetElapsedTime(sinkStart).TotalMilliseconds;
            if (sinkMs > SinkSpikeLogThresholdMs &&
                System.Diagnostics.Stopwatch.GetElapsedTime(Volatile.Read(ref _lastSpikeLogQpc)).TotalMilliseconds > 3000)
            {
                Volatile.Write(ref _lastSpikeLogQpc, System.Diagnostics.Stopwatch.GetTimestamp());
                _logger.LogWarning(
                    "[SYNC] 呈现段尖峰 {SinkMs:F1}ms 队列={Q} —— 帧间驱动调用（AHB 导入/退役销毁）或同线程 GC 停顿，为迟到帧直接来源",
                    sinkMs, _frameQueue.Count);
            }
            // 首帧已真正提交上屏：通知 A/V 启动编排等待点，
            // 使音频 WASAPI 启动不早于视频首帧上屏 -> 解决「声音比视频先出」。
            if (!_firstFramePresented)
            {
                _firstFramePresented = true;
                _firstFramePresentedTcs?.TrySetResult(true);
            }
        }
        finally
        {
            _pipelinePhase = PipelinePhaseReturn;
            ReturnFrame(frame); // Present 后归还到池
            _pipelinePhase = 0;
        }
    }
}
