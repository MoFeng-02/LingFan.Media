using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using LingFan.Media.Abstractions;
using LingFan.Media.Core.Platform;

namespace LingFan.Media.Core;

// MediaPlayer 的播放控制职责段（部分类）：Play/Pause/Stop/Seek 四个传输操作。
// 状态前置守卫先于任何管线/时钟动作；Seek 失败路径先收敛包通道写入者再抛出。
// Play/Seek 参与操作级串行化（_operationLock）；Pause/Stop 契约不阻塞，走轻量分层。
public sealed partial class MediaPlayer
{
    /// <inheritdoc />
    public async Task PlayAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 操作级串行化：与 Open/Seek/Dispose 互斥，防止启动编排与定位/释放交错成半态。
        await _operationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // 取锁后复查：等锁期间 Dispose 可能已完成、前序操作可能已改变状态。
            ObjectDisposedException.ThrowIf(_disposed, this);

            // 状态前置守卫（先于任何管线/时钟动作）：
            //   Playing -> 幂等早退（重复 Play 不重启管线、不重走启动编排）；
            //   Opening/Buffering/Error/未打开 -> 抛 InvalidOperationException，不得静默启动管线
            //   造成「状态标签与管线真实状况相反」的半态。
            var state = _controller.CurrentState;
            if (state == MediaState.Playing)
                return;
            if (!_controller.CanPlay(_demuxer != null))
                throw new InvalidOperationException($"当前状态 {state} 不允许播放（须先成功打开媒体源，且处于就绪/暂停/停止/结束态）。");

            try
            {
                // 内部时钟自走的解封装器（VLC 等）须透传恢复，否则时间线停在暂停点。
                (_demuxer as IPausableDemuxer)?.SetPaused(false);

                var currentState = _controller.CurrentState;
                if (currentState is MediaState.Ended or MediaState.Stopped)
                {
                    // 重播（Ended/Stopped -> Playing 无缝从头）：两条路径的管线都已退出——
                    // Ended 是循环自然排干退出；Stopped 是 Stop 取消退出且帧队列已被关闭。
                    // 直接 Start 会让解码入队命中已关闭的帧队列而故障，必须走完整重播编排：
                    //   1) SeekCoreAsync(0) 回绕 demuxer 到起点、重启读取线程、重填缓冲通道、
                    //      经 Flush 复位帧队列/解码器/时钟基准；
                    //   2) 时钟先归零并启动（用归零后的基准做同步判定，避免首帧被判「过去太久」被 Drop）；
                    //   3) _pipelineHost.StartAsync() 因 _isRunning==false 会重建 CTS 并重启双管线循环
                    //      （VideoPipeline/AudioPipeline 的 Start 可从排干态重启）。
                    // 持锁内直调无锁体：公开 SeekAsync 会再次取同一把锁（自死锁）。
                    await SeekCoreAsync(TimeSpan.Zero).ConfigureAwait(false);
                    // 重播（Ended->Playing）主时钟武装归零：自然 Ended 时 WASAPI 客户端仍 Running（尾音由设备自然放完），
                    // _startStopwatch 持续累计（数值不随重播归零）；而重播视频门控（MediaPipelineHost.StartAsync 内 SignalAudioReady 放行）
                    // 早于音频启动，若不在此解除武装，预滚动/门控窗口内同步器读到的主时钟是上一遍的陈旧值，
                    // 会把 PTS=0 重播首帧判为「落后过多 -> Drop」，画面冻结较长时间才切入。此处解除武装后，该窗口主时钟恒为 0，
                    // 首帧立即呈现；音频 Start（CaptureStartAnchor）会重新武装。
                    _audioOutput?.ResetPlaybackClock();
                    // 归零必须先于 StartAsync：新启动编排会在 StartAsync 内部等视频预滚动，
                    // 门控放行瞬间就已有帧可判定。若此时 _clock 仍停在上一次播放的结束位置，
                    // 无音频轨场景（主时钟回退到 _clock.Position）会把 PTS=0 的首帧判成落后过多 -> 全部 Drop。
                    // SeekCoreAsync 内 OnSeek->SeekTo(0) 已归零，此处为显式不变量加固（幂等）。
                    _clock?.Reset();
                    if (_pipelineHost != null) await _pipelineHost.StartAsync();   // 视频预滚动 -> 启动音频 -> 放行呈现
                    _clock?.Start();                     // 时钟在音频就绪后启动，避免起播前空走导致首帧被判过期 Drop
                }
                else
                {
                    if (_pipelineHost != null) await _pipelineHost.StartAsync();
                    _clock?.Start();
                }
                EnsureHighPrecisionTimer();
                TransitionState(MediaState.Playing);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "播放失败");
                // 状态与管线对齐：播放失败不能留在原状态标签（管线可能已半启动），
                // 与其余故障路径同口径收敛到 Error，调用方据此知道播放未成立。
                var errorArgs = new MediaErrorEventArgs(
                    MediaErrorCode.Unknown, "播放失败", ex, isFatal: true);
                _controller.OnError(errorArgs);
                ErrorOccurred?.Invoke(this, errorArgs);
                TransitionState(MediaState.Error);
            }
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <inheritdoc />
    public Task PauseAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 轻量分层：契约承诺不阻塞的纯内存状态转换，不参与操作锁——否则长 Seek/Open
        // 会把 Pause 阻塞数秒。各动作（时钟/管线宿主/状态机）逐组件线程安全；与重操作的
        // 并发由管线暂停标志与运行代号收敛（定位复位本就先暂停管线再清重置）。
        try
        {
            _clock?.Pause();
            _pipelineHost?.Pause();
            // 内部时钟自走的解封装器（VLC 等）须透传暂停，否则暂停期继续解码丢帧、恢复跳前。
            (_demuxer as IPausableDemuxer)?.SetPaused(true);
            TransitionState(MediaState.Paused);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "暂停失败");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 轻量分层：契约承诺「只下发停止请求、不阻塞」，不参与操作锁（同 PauseAsync）。
        // 停止是取消信号式收敛：管线/读线程各自按取消退出；与在途 Seek 的交错由
        // Seek 编排的状态复查收敛（非 Playing 态不恢复消费）。
        try
        {
            _clock?.Reset();
            _pipelineHost?.Stop();
            ReleaseHighPrecisionTimer();
            // 先停读取线程再清缓冲：停止后读线程不得继续读包 refill（内存持续增长，
            // 网络流下 HTTP 连接持续接收字节）。停止是异步收敛（契约不等待线程退出），
            // 取消生效前在途的至多一包残留由读线程的取消退出收敛，不构成无界增长。
            _bufferManager?.Stop();
            _bufferManager?.Clear();
            TransitionState(MediaState.Stopped);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "停止失败");
        }

        // 纯内存操作，返回 Task.CompletedTask（接口契约层）
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // 操作级串行化：并发 Seek 会交错「停读/清缓冲/重填」互相踩踏，与 Open/Play/Dispose 互斥。
        // 等锁受理 ct：等待期间取消即抛 OperationCanceledException（锁未取得，无需释放）。
        await _operationLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await SeekCoreAsync(position, ct).ConfigureAwait(false);
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>
    /// 定位编排体（无操作锁）：公开 <see cref="SeekAsync"/> 在锁内调用；
    /// <see cref="PlayAsync"/> 重播分支已持锁时直调本方法（再经公开入口会自死锁）。
    /// </summary>
    private async Task SeekCoreAsync(TimeSpan position, CancellationToken ct = default)
    {
        // 状态前置守卫（先于停读线程/清缓冲等任何动作）：未打开或 Opening/Error 态没有可定位的
        // 解封装器，定位无从执行——抛 InvalidOperationException，不得静默推进时钟/重填缓冲。
        if (!_controller.CanSeek(_demuxer != null))
            throw new InvalidOperationException($"当前状态 {_controller.CurrentState} 不允许定位（须先成功打开媒体源）。");

        try
        {
            // 1. 先停 BufferManager 读取线程（防止与 Demuxer.SeekAsync 竞争）
            _bufferManager?.Stop();
            if (_bufferManager?.ReaderTask != null)
            {
                // 取消是预期退出；其余异常说明读线程已因真实 I/O 故障死亡——留痕供诊断，
                // 定位编排继续（demuxer 位置未动，后续步骤自会暴露或收敛）。
                try { await _bufferManager.ReaderTask; }
                catch (OperationCanceledException) { }
                catch (Exception ex) { _logger.LogWarning(ex, "定位前读取线程非取消退出，故障详情见 ReaderFaulted 链路"); }
            }

            // 2. 清空缓冲队列（须在 Flush 之前，确保管线恢复后包队列已空，不会处理旧包）
            _bufferManager?.Clear();

            // 3. Demuxer 定位（此时读取线程已退出，无竞争）
            //    失败必须中止：解封装器留在原位置，若照常推进主时钟并按新位置重填缓冲，
            //    后续包时间戳会整体落后主时钟，表现为成批丢帧与「点了定位但没反应」的静默失效。
            if (_demuxer != null && !await _demuxer.SeekAsync(position, ct))
                throw new InvalidOperationException($"解封装器定位失败（目标 {position}）。");

            // 4. 时钟跳转（仅在定位成功后推进，避免失败路径上主时钟跑到数据前面）
            if (_clock != null)
            {
                _synchronizer?.OnSeek(position);
                // 无音频轨场景：主时钟回退到 _clock.Position（墙钟自走）。SeekTo 只设基准，
                // 若时钟此前被 Pause/Stop（_isRunning=false），Position 将恒停在定位点不推进，
                // 呈现侧 WaitUntilDue 永远等不到主时钟追近 PTS -> 画面冻结后提前 EOS。
                // 定位后显式 Start 使墙钟从定位点继续自走（有音频轨时音频游标接管，Start 幂等无害）。
                if (_controller.CurrentState == MediaState.Playing)
                    _clock.Start();
            }

            // 5. 管线刷新（异步等待管线暂停确认后再清空+重置，无 Thread.Sleep 阻塞。
            //    内部先暂停管线线程防止 DecodeAsync 与 Reset 竞争，清空帧队列+重置解码器，然后恢复）
            if (_pipelineHost != null)
                await _pipelineHost.FlushAsync();

            // 6. 重新填充缓冲（从新的 Demuxer 位置开始读取）
            if (_bufferManager != null)
            {
                // 定位前显式登记状态：播放中定位时通道仍然可写，无需重建；
                // 只有流已结束（通道曾关闭）时才重建，避免把仍在消费的管线连到已关闭的通道上。
                _bufferManager.PrepareForSeek();
                await _bufferManager.StartAsync(ct);

                // 重播（Ended->Playing）：流末 EOF 后 BufferManager.StartAsync 会
                // 经 ResetQueues() 重建全新的包通道实例（旧通道已 Complete 不可重开）。两条管线在 OpenAsync
                // 构造时按值捕获了旧通道引用，此处必须把其内部 _packetQueue 重新指向新通道——
                // 否则重播的解码循环会从已 Complete 的旧通道瞬间 EOF，排空 0 帧，二次播放呈现 0 帧。
                // 非 EOF 重播（播放中 Seek）下 ResetQueues 不触发，此处重指向同一实例，幂等无害。
                _videoPipeline?.SetPacketQueue(_bufferManager.VideoPacketQueue);
                _audioPipeline?.SetPacketQueue(_bufferManager.AudioPacketQueue);
            }

            // 7. 恢复消费：管线在定位复位后保持暂停，必须在包缓冲重填完成后才恢复；
            //    若管线在复位时已经退出，由管线自身拉起新的消费循环（幂等，不重复启动）。
            if (_pipelineHost != null && _controller.CurrentState == MediaState.Playing)
                await _pipelineHost.ResumeAfterSeekAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "定位失败");

            // 不变量：本方法任何返回/抛出路径结束后，若 State == Playing，两条管线的包通道必须仍有活着的写入者。
            // 定位发生在「读线程已停、缓冲已清空」之后，若直接抛出，包通道既无写入者也不会被 Complete，
            // 播放器会停在「状态说在播、画面永远不动」的半态——比定位本身失败更难发现，故先收敛再抛出。
            await RecoverAfterFailedSeekAsync(ct);

            ErrorOccurred?.Invoke(this, new MediaErrorEventArgs(
                MediaErrorCode.SeekFailed, "定位失败", ex));
            throw;
        }
    }
}
