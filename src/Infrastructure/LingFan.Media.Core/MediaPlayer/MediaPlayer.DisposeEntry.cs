using Microsoft.Extensions.Logging;
using LingFan.Media.Core.Platform;
namespace LingFan.Media.Core;

/// <summary>
/// MediaPlayer 的释放入口职责段（部分类，按职责拆分，编译期等价）。
/// DisposeAsync 分步释放编排与同步 Dispose 兜底；Step_* 各步实现在 Dispose 主段。
/// </summary>
public sealed partial class MediaPlayer
{
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;

        // 释放意图先于等锁登记：在途的播放启动编排经取消源尽快退出；新到达的公开操作被拒绝。
        _disposeRequested = true;
        CancelPlayStart();

        // 有界等操作锁：常见情形等在途 Open/Play/Seek 收尾后再释放，避免释放与装配/拆卸竞态；
        // 超时仍继续释放（各步防御式 try-catch + 管线 join 自有超时），保证 Dispose 永不挂起
        // （含事件回调内同步阻塞 Dispose 的病态重入）。_disposed 在取锁后才置位。
        bool locked = await _operationLock.WaitAsync(MediaPipelineTimeouts.OperationLockWait).ConfigureAwait(false);
        if (!locked)
            _logger.LogWarning("DisposeAsync 等操作锁超时（{Timeout}ms），继续释放",
                MediaPipelineTimeouts.OperationLockWait.TotalMilliseconds);
        try
        {
            if (_disposed) return;
            _disposed = true;
            await DisposeStepsAsync().ConfigureAwait(false);
        }
        finally
        {
            if (locked) _operationLock.Release();
        }
    }

    /// <summary>DisposeAsync 分步释放体（无操作锁，公开入口在锁内调用）。</summary>
    private async ValueTask DisposeStepsAsync()
    {
        _positionTimer?.Dispose();

        // 分步释放（下方步骤 1~13），每步独立 try-catch 不中断。
        // 逐步耗时观测：退出缓慢（秒级）问题的定位手段——静默步骤（5~11）的耗时从此可见，
        // 任一步骤 >300ms 立即告警点名，收尾输出全明细（与 [SYNC]/[FREEZE] 诊断风格一致）。
        long disposeStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var stepTimings = new List<string>(13);

        void LogStepTiming(string step, long startQpc)
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(startQpc).TotalMilliseconds;
            stepTimings.Add($"{step}={ms:F0}ms");
            Console.Error.WriteLine($"[DISPOSE] ← {step} 完成 {ms:F0}ms");
            if (ms > 300)
                _logger.LogWarning(
                    "[DISPOSE] 步骤 {Step} 耗时 {Ms:F0}ms（>300ms，退出缓慢的定位线索）", step, ms);
        }

        // stderr 直写（不经日志队列）：步骤内若发生原生死亡，最后一条"-> 进入"行即崩溃步骤。
        void StepEnter(string step) =>
            Console.Error.WriteLine($"[DISPOSE] → {step}");

        // 1. 停管线线程 (cts.Cancel + join 5s 超时)
        long stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("停管线");
        await Step_StopPipelinesAsync();
        LogStepTiming("停管线", stepQpc);

        // 2. 清空帧队列 (归还到 FramePool)
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("清队列");
        Step_ClearFrameQueues();
        LogStepTiming("清队列", stepQpc);

        // 3. 刷新解码器 (FlushAsync 取剩余帧并 Dispose；仅对已退出消费线程的解码器执行)
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("刷解码器");
        await Step_FlushDecodersAsync();
        LogStepTiming("刷解码器", stepQpc);

        // 4. 释放解码器
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("释放解码器");
        Step_DisposeDecoders();
        LogStepTiming("释放解码器", stepQpc);

        // 5. 释放渲染器 (Detach + Dispose 本会话创建的实例)
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("渲染器");
        Step_DisposeRenderer();
        LogStepTiming("渲染器", stepQpc);

        // 6. 释放音频输出
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("音频输出");
        Step_DisposeAudioOutput();
        LogStepTiming("音频输出", stepQpc);

        // 7. 释放帧对象池（所有帧已归还）
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("帧池");
        Step_DisposeFramePools();
        LogStepTiming("帧池", stepQpc);

        // 8. 清空 BufferManager
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("缓冲");
        Step_ClearBufferManager();
        LogStepTiming("缓冲", stepQpc);

        // 9. 关闭 Demuxer
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("Demuxer");
        await Step_CloseDemuxerAsync();
        LogStepTiming("Demuxer", stepQpc);

        // 10. 关闭 MediaStream
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("流");
        Step_CloseStream();
        LogStepTiming("流", stepQpc);

        // 11. 重置 Clock
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("时钟");
        Step_ResetClock();
        LogStepTiming("时钟", stepQpc);

        // 12. 关闭 Session
        stepQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        StepEnter("会话");
        await Step_CloseSessionAsync();
        LogStepTiming("会话", stepQpc);

        // 13. 归还高精度定时器（与 PlayAsync 配对，避免整机定时器泄漏）
        ReleaseHighPrecisionTimer();

        var totalMs = System.Diagnostics.Stopwatch.GetElapsedTime(disposeStart).TotalMilliseconds;
        var detail = string.Join(" ", stepTimings);
        _logger.LogInformation("[DISPOSE] 释放完成：总 {Total:F0}ms ｜ {Detail}", totalMs, detail);
        Console.Error.WriteLine($"[DISPOSE] 释放完成：总 {totalMs:F0}ms ｜ {detail}");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;

        // 释放意图先于等锁登记：在途播放启动尽快退出；新到达的公开操作被拒绝。
        _disposeRequested = true;
        CancelPlayStart();

        // 有界等操作锁（同步路径同 DisposeAsync 口径）：无在途操作时立即取得；
        // 超时仍继续释放，保证同步兜底永不挂起。
        bool locked = _operationLock.Wait(MediaPipelineTimeouts.OperationLockWait);
        if (!locked)
            _logger.LogWarning("Dispose 等操作锁超时（{Timeout}ms），继续释放",
                MediaPipelineTimeouts.OperationLockWait.TotalMilliseconds);
        try
        {
            if (_disposed) return;
            _disposed = true;
            DisposeSteps();
        }
        finally
        {
            if (locked) _operationLock.Release();
        }
    }

    /// <summary>同步 Dispose 清理体（无操作锁，公开入口在锁内调用）。</summary>
    private void DisposeSteps()
    {
        // 同步快速释放兜底——做自己的同步清理路径
        // 硬性规定：禁止调用 DisposeAsync().GetAwaiter().GetResult()（伪异步）
        try
        {
            lock (_stateLock)
            {
                _positionTimer?.Dispose();

                // 时长收尾巡检定时器挂在 host 上：只停管线不会销毁它，释放后它仍会周期性回调
                // 已释放的主时钟与管线，故必须先停 host。
                try { _pipelineHost?.Stop(); } catch { }

                // 同步停止管线（发 cts.Cancel）
                try { _bufferManager?.Stop(); } catch { }
                try { _videoPipeline?.Stop(); } catch { }
                try { _audioPipeline?.Stop(); } catch { }
                try { _subtitleProcessor?.Stop(); } catch { }
            }

            // 等待管线线程退出（同步，2s 超时）
            // 确保 SemaphoreSlim.Dispose 不与正在进行的 WaitAsync/Release 并发
            try
            {
                var tasks = new List<Task>();
                if (_videoPipeline?.PipelineTask != null)
                    tasks.Add(_videoPipeline.PipelineTask);
                if (_audioPipeline?.PipelineTask != null)
                    tasks.Add(_audioPipeline.PipelineTask);
                if (_subtitleProcessor?.ProcessTask != null)
                    tasks.Add(_subtitleProcessor.ProcessTask);
                // BufferManager 读取线程也须 join——不等它退出就释放 Demuxer 会跨线程 use-after-free。
                if (_bufferManager?.ReaderTask != null)
                    tasks.Add(_bufferManager.ReaderTask);
                if (tasks.Count > 0)
                    Task.WaitAll(tasks.ToArray(), MediaPipelineTimeouts.PipelineTaskWait);
            }
            catch { } // AggregateException（线程异常）或 TimeoutException 均忽略

            // 释放管线内部资源（解码锁和 CTS；管线自身保证 join 超时不释放）
            try { _videoPipeline?.Dispose(); } catch { }
            try { _audioPipeline?.Dispose(); } catch { }
            try { _subtitleProcessor?.Dispose(); } catch { }

            // 同步清空帧队列（归还到池）
            try { _frameQueue?.Clear(_videoFramePool); } catch { }
            try { _sampleQueue?.Clear(_audioFramePool); } catch { }

            // 原生资源释放与字段清空在状态锁内完成，与属性 setter / Pause / Stop 的组件访问互斥；
            // 对应消费线程未退出的资源有意保留不释放，避免与在途原生调用竞态。
            lock (_stateLock)
            {
                if (AudioConsumersQuiescent)
                {
                    try { _timeStretch?.Dispose(); } catch { }
                }
                else
                {
                    _logger.LogError("音频管线线程未退出，跳过释放时间拉伸引擎（有意保留）");
                }

                if (VideoConsumersQuiescent)
                {
                    try { _videoDecoder?.Dispose(); } catch { }
                    try { _videoFramePool?.Dispose(); } catch { }
                }
                else
                {
                    _logger.LogError("视频管线线程未退出，跳过释放视频解码器与帧池（有意保留，避免释放仍在使用的原生上下文）");
                }

                if (AudioConsumersQuiescent)
                {
                    try { _audioDecoder?.Dispose(); } catch { }
                    try { _audioOutput?.Dispose(); } catch { }
                    try { _audioFramePool?.Dispose(); } catch { }
                }
                else
                {
                    _logger.LogError("音频管线线程未退出，跳过释放音频解码器、输出与帧池（有意保留，避免与在途调用竞态）");
                }

                if (SubtitleConsumersQuiescent)
                {
                    try { _subtitleDecoder?.Dispose(); } catch { }
                }
                else
                {
                    _logger.LogError("字幕处理线程未退出，跳过释放字幕解码器（有意保留）");
                }

                // 渲染器归本会话所有：Detach 解绑后 Dispose。
                if (VideoConsumersQuiescent)
                {
                    try { _videoRenderer?.Detach(); } catch { }
                    try { _videoRenderer?.Dispose(); } catch { }
                }
                else
                {
                    _logger.LogError("视频管线线程未退出，跳过解绑和释放渲染器（有意保留）");
                }

                if (ReaderQuiescent)
                {
                    try { _demuxer?.Close(); } catch { }
                    try { _demuxer?.Dispose(); } catch { }
                    try { _stream?.Close(); } catch { }
                }
                else
                {
                    _logger.LogError("缓冲读取线程未退出，跳过关闭解封装器与媒体流（有意保留，避免与在途读取竞态）");
                }

                try { _bufferManager?.Clear(); } catch { }

                // 归还高精度定时器（与 PlayAsync 配对，避免整机定时器泄漏）
                try { ReleaseHighPrecisionTimer(); } catch { }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "同步 Dispose 兜底异常");
        }
    }
}
