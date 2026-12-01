using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

// SubtitleProcessor 的 处理循环（SubtitleLoop/CheckCurrentSubtitle） 职责段（部分类，由 SubtitleProcessor.cs 按职责拆分，编译期等价）。
// 字段/ctor 与对外控制面（Start/Pause/Stop/Clear）在主文件。
public sealed partial class SubtitleProcessor
{
    private async Task SubtitleLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (_isPaused)
                {
                    _pauseAcknowledged = true;
                    _pauseAckTcs?.TrySetResult(true);
                    await Task.Delay(50, _cts.Token);
                    continue;
                }

                // 1. 解码新的字幕包（加锁防止与 Clear/Reset 竞态）
                if (_packetQueue.TryDequeue(out var packet) && packet != null)
                {
                    await _decodeLock.WaitAsync(_cts.Token);
                    try
                    {
                        // 解码锁获取超时期间 Clear 可能跳过 Reset，此处补做，确保解码器内部状态必然复位
                        if (_pendingDecoderReset)
                        {
                            _decoder.Reset();
                            _pendingDecoderReset = false;
                        }

                        // 双重检查：获取锁后确认未暂停（防止在等待锁期间被 Clear 暂停）
                        if (_isPaused)
                        {
                            packet.Dispose();
                            continue; // finally 会释放锁，跳回循环顶部进入暂停分支
                        }

                        SubtitleFrame? subtitleFrame;
                        try
                        {
                            subtitleFrame = await _decoder.DecodeAsync(packet);
                        }
                        finally
                        {
                            packet.Dispose();
                        }

                        if (subtitleFrame != null)
                        {
                            lock (_subtitleLock)
                            {
                                _cachedSubtitles.Add(subtitleFrame);
                            }
                        }
                    }
                    finally
                    {
                        _decodeLock.Release();
                    }
                }

                // 2. 检查当前应显示的字幕
                CheckCurrentSubtitle();

                // 3. 低频检查（10Hz）
                await Task.Delay(100, _cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "字幕处理异常");
        }
        finally
        {
            _isRunning = false;
        }
    }

    private void CheckCurrentSubtitle()
    {
        var position = _clock.Position;

        SubtitleFrame? newSubtitle = null;

        lock (_subtitleLock)
        {
            // 查找当前时间应显示的字幕
            foreach (var subtitle in _cachedSubtitles)
            {
                if (position >= subtitle.Start && position < subtitle.End)
                {
                    newSubtitle = subtitle;
                    break;
                }
            }

            // 如果字幕变化了，触发事件
            if (!ReferenceEquals(newSubtitle, _currentSubtitle))
            {
                _currentSubtitle = newSubtitle;
            }
            else
            {
                return; // 无变化
            }
        }

        // 在锁外触发事件
        SubtitleReceived?.Invoke(this, newSubtitle);
    }
}
