using System;

namespace LingFan.Media.Core;

// MediaPipelineHost 的时长终局段（EnsureDurationFinaleTimer/OnDurationFinaleTick/停止与定位复位/分离），部分类，由 MediaPipelineHost.cs 按职责拆分，编译期等价。
public sealed partial class MediaPipelineHost
{
    /// <summary>
    /// 确保时长收尾巡检定时器在运行（幂等；未启用门控时不创建）。
    /// 巡检周期 250ms：主时钟越过时长即记录武装时刻，宽限期内解码自然收尾则无事发生；
    /// 宽限期到期仍未收尾则强制视频管线收尾。纯内存判定 + 线程池回调，不占用管线线程。
    /// </summary>
    private void EnsureDurationFinaleTimer()
    {
        lock (_completionLock)
        {
            if (!_durationFinaleEnabled || _durationFinaleTimer != null)
                return;
            _durationFinaleTimer = new Timer(OnDurationFinaleTick, null,
                TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
        }
    }

    /// <summary>
    /// 时长收尾巡检（线程池线程）。主时钟到达时长后启动宽限窗口；到期强制视频收尾。
    /// 时钟回退（用户 seek 回跳）时解除武装，等待下一次自然到达时长。
    /// </summary>
    private void OnDurationFinaleTick(object? state)
    {
        VideoPipeline? videoToFinish = null;
        lock (_completionLock)
        {
            if (!_durationFinaleEnabled || _completionRaised || _finaleForced)
                return;
            // 音频侧尚未自然收尾时不武装：时长收尾只解决「音频已完、视频解码仍在追赶」的拖延。
            if (_audioPipeline != null && !_audioCompleted)
                return;

            TimeSpan master;
            try { master = _masterClockReader!(); }
            catch { return; }

            if (master < _mediaDuration)
            {
                // 时钟未达时长（含 seek 回跳）：解除武装。
                _finaleArmQpc = 0;
                return;
            }

            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_finaleArmQpc == 0)
            {
                _finaleArmQpc = now;
                return;
            }
            if (System.Diagnostics.Stopwatch.GetElapsedTime(_finaleArmQpc) < DurationFinaleGrace)
                return;

            // 宽限期到期：视频仍未自然收尾（超实时能力软解的典型场景），强制按自然完成收尾。
            _finaleForced = true;
            videoToFinish = _videoPipeline;
        }

        // 锁外调用：FinishAtDuration 内部会停解码循环并触发 Completed -> OnPipelineCompleted 重入本锁。
        videoToFinish?.FinishAtDuration();
    }

    /// <summary>
    /// 暂停两条管线（纯内存：设标志位）。
    /// </summary>
    public void Pause()
    {
        _videoPipeline?.Pause();
        _audioPipeline?.Pause();
        _subtitleProcessor?.Pause();
    }

    /// <summary>
    /// 停止两条管线（只调 cts.Cancel，不等待线程退出）。
    /// </summary>
    public void Stop()
    {
        lock (_completionLock)
        {
            _finaleArmQpc = 0;
            _durationFinaleTimer?.Dispose();
            _durationFinaleTimer = null;
        }
        _videoPipeline?.Stop();
        _audioPipeline?.Stop();
        _subtitleProcessor?.Stop();
    }

    /// <summary>
    /// 定位复位：把两条管线与字幕处理器带回「可继续消费新包」的状态，是 seek 的唯一复位入口。
    /// </summary>
    /// <remarks>
    /// <para>先清完成门控再复位管线：否则上一次播放残留的完成态会在定位后立刻判定播放结束。</para>
    /// <para>各管线复位内部两阶段保证——暂停确认（快速路径，TaskCompletionSource）+ 解码锁（慢速路径，确保 Reset 不与 DecodeAsync 并发）。</para>
    /// <para>复位后管线保持暂停，须在包缓冲重填完成后再调用 <see cref="ResumeAfterSeekAsync"/>。</para>
    /// </remarks>
    public async Task FlushAsync()
    {
        lock (_completionLock)
        {
            _videoCompleted = false;
            _audioCompleted = false;
            _completionRaised = false;
            _finaleForced = false;
            _finaleArmQpc = 0;
        }

        if (_videoPipeline != null)
            await _videoPipeline.ResetForSeekAsync();
        if (_audioPipeline != null)
            await _audioPipeline.ResetForSeekAsync();
        if (_subtitleProcessor != null)
            await _subtitleProcessor.ClearAsync();
    }

    /// <summary>
    /// 定位后恢复播放。对仍在运行的管线只解除暂停，不重复启动消费循环；
    /// 管线已在定位复位前退出时，由各管线自行拉起新的消费循环。
    /// </summary>
    public async Task ResumeAfterSeekAsync()
    {
        _videoPipeline?.ResumeAfterSeek();
        if (_audioPipeline != null)
            await _audioPipeline.ResumeAfterSeekAsync();
    }

    /// <summary>
    /// 分离管线（先退订事件再释放引用）。
    /// </summary>
    /// <remarks>
    /// 必须先退订：否则旧管线晚到的 Completed/Faulted 仍送达本宿主，
    /// 经 PlaybackFaulted 污染复用本播放器的新会话状态。
    /// </remarks>
    public void Detach()
    {
        lock (_completionLock)
        {
            _durationFinaleTimer?.Dispose();
            _durationFinaleTimer = null;
            _durationFinaleEnabled = false;
        }
        if (_videoPipeline != null)
        {
            _videoPipeline.Completed -= OnPipelineCompleted;
            _videoPipeline.Faulted -= OnPipelineFaulted;
        }
        if (_audioPipeline != null)
        {
            _audioPipeline.Completed -= OnPipelineCompleted;
            _audioPipeline.Faulted -= OnPipelineFaulted;
        }
        _videoPipeline = null;
        _audioPipeline = null;
        _subtitleProcessor = null;
    }
}
