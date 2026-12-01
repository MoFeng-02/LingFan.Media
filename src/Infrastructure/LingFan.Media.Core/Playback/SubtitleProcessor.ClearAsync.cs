using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

// SubtitleProcessor 的 清空与暂停恢复（ClearAsync 两阶段清空） 职责段（部分类，由 SubtitleProcessor.cs 按职责拆分，编译期等价）。
// 字段/ctor 与对外控制面（Start/Pause/Stop/Clear）在主文件。
public sealed partial class SubtitleProcessor
{
    /// <summary>
    /// 清空缓存的字幕帧（Seek 后调用）。异步版本，优先使用。
    /// 先暂停处理线程，等待确认或获取解码锁后清空和重置，最后恢复运行。
    /// </summary>
    /// <remarks>
    /// <para>两阶段安全保证：</para>
    /// <list type="number">
    /// <item>暂停确认（150ms 超时）：快速路径，使用 TaskCompletionSource 信号通知</item>
    /// <item>解码锁（2s 超时）：慢速路径，处理线程卡在长解码中时等待解码完成</item>
    /// </list>
    /// <para>即使暂停确认超时，解码锁也能确保 Reset 不与 DecodeAsync 并发。</para>
    /// <para>字幕循环频率低（10Hz），超时设为 150ms 以覆盖 Task.Delay(100)。</para>
    /// <para>RunContinuationsAsynchronously 避免续体在处理线程执行。</para>
    /// </remarks>
    public async Task ClearAsync()
    {
        var shouldResume = _isRunning && !_isPaused;
        if (_isRunning)
        {
            _pauseAckTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pauseAcknowledged = false;
            _isPaused = true;

            // 阶段1: 等待暂停确认（快速路径，150ms 超时）
            try
            {
                await _pauseAckTcs.Task.WaitAsync(TimeSpan.FromMilliseconds(150));
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("字幕处理暂停确认超时（150ms），等待解码锁确保安全");
            }

            // 阶段2: 获取解码锁（慢速路径，确保无 DecodeAsync 在执行）
            if (await _decodeLock.WaitAsync(TimeSpan.FromSeconds(2)))
            {
                try
                {
                    lock (_subtitleLock)
                    {
                        _cachedSubtitles.Clear();
                        _currentSubtitle = null;
                    }
                    _decoder.Reset();
                }
                finally
                {
                    _decodeLock.Release();
                }
            }
            else
            {
                _logger.LogError("字幕处理解码锁获取超时（2s），标记延迟 Reset 防止竞态崩溃");
                lock (_subtitleLock)
                {
                    _cachedSubtitles.Clear();
                    _currentSubtitle = null;
                }
                _pendingDecoderReset = true;   // 锁超时未做 Reset，待处理线程下次进入锁时补做，确保解码器状态必然复位
            }
        }
        else
        {
            // 处理线程未运行，无需锁
            lock (_subtitleLock)
            {
                _cachedSubtitles.Clear();
                _currentSubtitle = null;
            }
            _decoder.Reset();
        }

        if (shouldResume)
        {
            _isPaused = false;
        }
    }
}
