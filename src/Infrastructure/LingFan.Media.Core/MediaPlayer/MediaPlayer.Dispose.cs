using Microsoft.Extensions.Logging;
using LingFan.Media.Core.Platform;

namespace LingFan.Media.Core;

/// <summary>
/// MediaPlayer 的 Dispose 职责段（部分类，由 MediaPlayer.cs 按职责拆分，编译期等价）。
/// 字段与核心编排（ctor/OpenAsync/PlayAsync/PauseAsync/StopAsync/SeekAsync/DisposeAsync/Dispose）在主文件；
/// Session 级对象在 OpenAsync 延迟创建，DisposeAsync 分步释放、每步独立 try-catch。
/// 原生资源只在对应消费线程确认退出（管线 IsQuiescent / 读线程已结束）后释放；超时未退出时
/// 有意保留不释放，避免与在途原生调用竞态。
/// </summary>
public sealed partial class MediaPlayer
{
    // 对应消费线程是否已退出：只有已退出才可 Flush/Dispose 它们使用的解码器、输出与解封装器。
    private bool VideoConsumersQuiescent => _videoPipeline is null || _videoPipeline.IsQuiescent;
    private bool AudioConsumersQuiescent => _audioPipeline is null || _audioPipeline.IsQuiescent;
    private bool SubtitleConsumersQuiescent => _subtitleProcessor is null || _subtitleProcessor.IsQuiescent;
    private bool ReaderQuiescent => _bufferManager is null || _bufferManager.IsQuiescent;

    private async Task Step_StopPipelinesAsync()
    {
        try
        {
            // 先停 BufferManager 读取线程
            _bufferManager?.Stop();

            // 时长收尾巡检定时器挂在 host 上：只停管线不会销毁它，释放后它仍会周期性回调
            // 已释放的主时钟与管线，故必须先停 host。
            try { _pipelineHost?.Stop(); } catch { }

            _videoPipeline?.Stop();
            _audioPipeline?.Stop();
            _subtitleProcessor?.Stop();

            // 等待管线线程退出（5s 超时）
            var timeout = MediaPipelineTimeouts.PipelineJoin;
            var tasks = new List<Task>();

            if (_bufferManager?.ReaderTask != null)
                tasks.Add(_bufferManager.ReaderTask);

            if (_videoPipeline?.PipelineTask != null)
                tasks.Add(_videoPipeline.PipelineTask);

            if (_audioPipeline?.PipelineTask != null)
                tasks.Add(_audioPipeline.PipelineTask);

            if (_subtitleProcessor?.ProcessTask != null)
                tasks.Add(_subtitleProcessor.ProcessTask);

            if (tasks.Count > 0)
            {
                var allTasks = Task.WhenAll(tasks);
                try
                {
                    await allTasks.WaitAsync(timeout);
                }
                catch (TimeoutException)
                {
                    // 诊断：精确记录是哪个任务没退出，避免盲猜，便于复现时直接定位。
                    var pending = new List<string>();
                    if (_bufferManager?.ReaderTask is { } bt && !bt.IsCompleted) pending.Add("BufferManager.ReaderTask");
                    if (_videoPipeline?.PipelineTask is { } vt && !vt.IsCompleted) pending.Add("VideoPipeline.PipelineTask");
                    if (_audioPipeline?.PipelineTask is { } at && !at.IsCompleted) pending.Add("AudioPipeline.PipelineTask");
                    if (_subtitleProcessor?.ProcessTask is { } st && !st.IsCompleted) pending.Add("SubtitleProcessor.ProcessTask");
                    var which = pending.Count > 0 ? string.Join(", ", pending) : "未知（可能已超时但状态竞态）";
                    _logger.LogError("管线线程退出超时（{TimeoutMs}ms），未完成任务 = {Pending}；后续只释放已确认退出线程的资源",
                        (int)timeout.TotalMilliseconds, which);
                }
            }

            // 线程已退出（或超时）时释放管线内部资源：管线自身保证超时不释放解码锁/CTS。
            try { _videoPipeline?.Dispose(); } catch { }
            try { _audioPipeline?.Dispose(); } catch { }
            try { _subtitleProcessor?.Dispose(); } catch { }

            lock (_stateLock)
            {
                if (AudioConsumersQuiescent)
                {
                    try { _timeStretch?.Dispose(); } catch { }
                    _timeStretch = null;
                }
                else
                {
                    _logger.LogError("音频管线线程未退出，跳过释放时间拉伸引擎（有意保留，避免与在途调用竞态）");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DisposeAsync 步骤1: 停止管线异常");
        }
    }

    private void Step_ClearFrameQueues()
    {
        try
        {
            _frameQueue?.Clear(_videoFramePool);
            _sampleQueue?.Clear(_audioFramePool);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DisposeAsync 步骤2: 清空帧队列异常");
        }
    }

    private async ValueTask Step_FlushDecodersAsync()
    {
        try
        {
            // 只有消费线程已退出的解码器才可 Flush：线程仍卡在原生调用内时 Flush 会并发改写同一原生上下文。
            if (_videoDecoder != null)
            {
                if (VideoConsumersQuiescent)
                {
                    var frame = await _videoDecoder.FlushAsync();
                    if (frame != null)
                    {
                        if (_videoFramePool != null)
                            _videoFramePool.Return(frame);
                        else
                            frame.Dispose();
                    }
                }
                else
                {
                    _logger.LogError("视频管线线程未退出，跳过视频解码器 Flush（避免与在途原生调用竞态）");
                }
            }

            if (_audioDecoder != null)
            {
                if (AudioConsumersQuiescent)
                {
                    var frame = await _audioDecoder.FlushAsync();
                    if (frame != null)
                    {
                        if (_audioFramePool != null)
                            _audioFramePool.Return(frame);
                        else
                            frame.Dispose();
                    }
                }
                else
                {
                    _logger.LogError("音频管线线程未退出，跳过音频解码器 Flush（避免与在途原生调用竞态）");
                }
            }

            if (_subtitleDecoder != null)
            {
                if (SubtitleConsumersQuiescent)
                    _ = await _subtitleDecoder.FlushAsync();
                else
                    _logger.LogError("字幕处理线程未退出，跳过字幕解码器 Flush（避免与在途原生调用竞态）");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DisposeAsync 步骤3: 刷新解码器异常");
        }
    }

    private void Step_DisposeDecoders()
    {
        if (VideoConsumersQuiescent)
        {
            try { _videoDecoder?.Dispose(); } catch (Exception ex) { _logger.LogWarning(ex, "释放视频解码器异常"); }
            _videoDecoder = null;
        }
        else
        {
            _logger.LogError("视频管线线程未退出，跳过释放视频解码器（有意保留，避免释放仍在使用的原生上下文）");
        }

        if (AudioConsumersQuiescent)
        {
            try { _audioDecoder?.Dispose(); } catch (Exception ex) { _logger.LogWarning(ex, "释放音频解码器异常"); }
            _audioDecoder = null;
        }
        else
        {
            _logger.LogError("音频管线线程未退出，跳过释放音频解码器（有意保留，避免释放仍在使用的原生上下文）");
        }

        if (SubtitleConsumersQuiescent)
        {
            try { _subtitleDecoder?.Dispose(); } catch (Exception ex) { _logger.LogWarning(ex, "释放字幕解码器异常"); }
            _subtitleDecoder = null;
        }
        else
        {
            _logger.LogError("字幕处理线程未退出，跳过释放字幕解码器（有意保留，避免释放仍在使用的原生上下文）");
        }
    }

    private void Step_DisposeRenderer()
    {
        // 视频线程仍可能进入迟到的 Present；与解码器/音频输出同样采用静止守卫。
        // 超时宁可保留渲染器，也不能让 Detach/Dispose 与原生呈现并发。
        if (!VideoConsumersQuiescent)
        {
            _logger.LogError("视频管线线程未退出，跳过解绑和释放渲染器（有意保留，避免与在途 Present 竞态）");
            return;
        }

        // 渲染器归本会话所有（工厂每次 Create 返回新实例），释放时 Detach 解绑会话资源再 Dispose。
        IVideoRenderer? renderer;
        lock (_stateLock)
        {
            renderer = _videoRenderer;
            _videoRenderer = null;
        }
        if (renderer is null) return;
        try { renderer.Detach(); }
        catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤5: 解绑渲染器异常"); }
        try { renderer.Dispose(); }
        catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤5: 释放渲染器异常"); }
    }

    private void Step_DisposeAudioOutput()
    {
        lock (_stateLock)
        {
            var output = _audioOutput;
            _audioOutput = null;
            if (output is null) return;
            if (!AudioConsumersQuiescent)
            {
                _logger.LogError("音频管线线程未退出，跳过释放音频输出（有意保留，避免与在途提交竞态）");
                return;
            }
            try { output.Dispose(); }
            catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤6: 释放音频输出异常"); }
        }
    }

    /// <summary>
    /// 释放帧对象池（步骤7，所有帧已归还后调用）。
    /// </summary>
    private void Step_DisposeFramePools()
    {
        lock (_stateLock)
        {
            if (VideoConsumersQuiescent)
            {
                try { _videoFramePool?.Dispose(); } catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤7: 释放视频帧池异常"); }
                _videoFramePool = null;
            }
            else
            {
                _logger.LogError("视频管线线程未退出，跳过释放视频帧池（有意保留）");
            }

            if (AudioConsumersQuiescent)
            {
                try { _audioFramePool?.Dispose(); } catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤7: 释放音频帧池异常"); }
                _audioFramePool = null;
            }
            else
            {
                _logger.LogError("音频管线线程未退出，跳过释放音频帧池（有意保留）");
            }
        }
    }

    private void Step_ClearBufferManager()
    {
        try { _bufferManager?.Clear(); }
        catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤7: 清空缓冲异常"); }
    }

    private async ValueTask Step_CloseDemuxerAsync()
    {
        if (!ReaderQuiescent)
        {
            _logger.LogError("缓冲读取线程未退出，跳过关闭解封装器（有意保留，避免与在途原生调用竞态）");
            return;
        }
        try { if (_demuxer != null) await _demuxer.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤9: 关闭 Demuxer 异常"); }
    }

    private void Step_CloseStream()
    {
        if (!ReaderQuiescent)
        {
            _logger.LogError("缓冲读取线程未退出，跳过关闭媒体流（有意保留，避免与在途读取竞态）");
            return;
        }
        try { _stream?.Close(); }
        catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤9: 关闭流异常"); }
    }

    private void Step_ResetClock()
    {
        lock (_stateLock)
        {
            try { _clock?.Reset(); }
            catch (Exception ex) { _logger.LogWarning(ex, "DisposeAsync 步骤10: 重置时钟异常"); }
        }
    }

    private async ValueTask Step_CloseSessionAsync()
    {
        try
        {
            if (_session != null)
                await _session.CloseAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "DisposeAsync 步骤11: 关闭会话异常");
        }
    }

    private async Task CleanupAsync()
    {
        // 重复打开与打开失败共用的会话拆卸：与 Dispose 同口径停掉全部会话资源，
        // 并把所有会话字段清空——否则旧 host 的定时器、旧管线晚到事件与旧会话元数据
        // 仍会挂在播放器上，新会话只覆盖自己创建的那部分字段。
        // 第一段（登记停止/退订/置空 host 引用）在状态锁内完成，与属性 setter、Pause/Stop 的组件访问互斥。
        lock (_stateLock)
        {
            _positionTimer?.Dispose();
            _positionTimer = null;

            // 时长收尾巡检定时器挂在 host 上：先停 host 再停管线；退订宿主事件并解除管线绑定，
            // 旧 host 此后不再持有旧管线，晚到的 Completed/Faulted 也不会送回本播放器。
            try { _pipelineHost?.Stop(); } catch { }
            if (_pipelineHost is not null)
            {
                _pipelineHost.PlaybackCompleted -= OnPlaybackCompleted;
                _pipelineHost.PlaybackFaulted -= OnPlaybackFaulted;
                try { _pipelineHost.Detach(); } catch { }
                _pipelineHost = null;
            }

            if (_subtitleProcessor is not null)
                _subtitleProcessor.SubtitleReceived -= OnSubtitleReceived;

            try { _bufferManager?.Stop(); } catch { }
            try { _videoPipeline?.Stop(); } catch { }
            try { _audioPipeline?.Stop(); } catch { }
            try { _subtitleProcessor?.Stop(); } catch { }
        }

        // 等待管线线程退出（异步，2s 超时）
        // OpenAsync 失败时管线通常未 Start（PipelineTask==null），但防御性处理
        var tasks = new List<Task>();
        if (_videoPipeline?.PipelineTask != null)
            tasks.Add(_videoPipeline.PipelineTask);
        if (_audioPipeline?.PipelineTask != null)
            tasks.Add(_audioPipeline.PipelineTask);
        if (_subtitleProcessor?.ProcessTask != null)
            tasks.Add(_subtitleProcessor.ProcessTask);
        // BufferManager 读取线程也须 join（与上处对称）。
        if (_bufferManager?.ReaderTask != null)
            tasks.Add(_bufferManager.ReaderTask);
        if (tasks.Count > 0)
        {
            try { await Task.WhenAll(tasks).WaitAsync(MediaPipelineTimeouts.PipelineTaskWait); }
            catch { }
        }

        // 管线自身保证 join 超时不释放解码锁/CTS；这里先释放管线内部资源（不触碰 setter 可见字段）。
        try { _videoPipeline?.Dispose(); } catch { }
        try { _audioPipeline?.Dispose(); } catch { }
        try { _subtitleProcessor?.Dispose(); } catch { }
        try { _frameQueue?.Clear(_videoFramePool); } catch { }
        try { _sampleQueue?.Clear(_audioFramePool); } catch { }

        // 原生资源释放与字段清空在状态锁内完成：属性 setter / Pause / Stop 要么看到完整旧会话，要么看到 null。
        MediaSession? closingSession;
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

            // 渲染器归本会话所有：Detach 解绑会话资源后 Dispose。
            try { _videoRenderer?.Detach(); } catch { }
            try { _videoRenderer?.Dispose(); } catch { }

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
            try { _clock?.Reset(); } catch { }
            try { ReleaseHighPrecisionTimer(); } catch { }

            closingSession = _session;

            // 清空全部会话字段：新会话不创建的组件（如切换为纯视频媒体后的音频输出）不得残留旧引用；
            // 失败重开时公开 Session/Duration/Position 回到「未打开」口径。
            _videoPipeline = null;
            _audioPipeline = null;
            _subtitleProcessor = null;
            _timeStretch = null;
            _frameQueue = null;
            _sampleQueue = null;
            _bufferManager = null;
            _synchronizer = null;
            _clock = null;
            _videoDecoder = null;
            _audioDecoder = null;
            _subtitleDecoder = null;
            _videoRenderer = null;
            _audioOutput = null;
            _demuxer = null;
            _stream = null;
            _session = null;
            _videoFramePool = null;
            _audioFramePool = null;
            _useAudioPlaybackClock = false;
        }

        try
        {
            if (closingSession is not null)
                await closingSession.CloseAsync().ConfigureAwait(false);
        }
        catch { }
    }

}
