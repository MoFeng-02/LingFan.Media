using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

// BufferManager 的预读取循环职责段：ReaderLoopAsync 主循环与缓冲统计/就绪判定。
// 分部成员与主文件字段共享同一实例状态（partial 类，编译期等价）。
public sealed partial class BufferManager
{
// 预读取循环：交织读取视频/音频/字幕包写入通道，判定 Buffering/Ready 转换；CheckReady/OnBufferProgressChanged 均在本循环内调用。
// 缓冲统计由包通道在写入成功/取走时记账（StatTrackedPacketChannel），本循环不再手动累加。
    private async Task ReaderLoopAsync(
        CancellationToken internalCt,
        TaskCompletionSource<bool> readyTcs)
    {
        try
        {
            while (true)
            {
                internalCt.ThrowIfCancellationRequested();
                var packet = await _demuxer.ReadPacketAsync(internalCt);
                if (internalCt.IsCancellationRequested)
                {
                    packet?.Dispose();
                    internalCt.ThrowIfCancellationRequested();
                }
                if (packet == null)
                {
                    // 定位后未读到任何包即遇流末：落点可能超出可解码范围，或读链路已经断开。
                    // 照常关闭通道（否则读取线程悬挂、消费侧永久空转），但留下可定位的上下文，
                    // 避免把「定位后读链路断裂」静默伪装成「播放完毕」。
                    if (_seekPending)
                    {
                        _seekPending = false;
                        _logger.LogWarning("定位后未读到任何包即遇流末（落点可能超出可解码范围，或读链路已断开）");
                    }

                    // 流结束，标记队列完成
                    Complete();
                    lock (_stateLock)
                    {
                        _state = BufferState.Ready;
                        _isReady = true;
                    }
                    OnBufferProgressChanged();
                    readyTcs.TrySetResult(true);
                    return;
                }

                // 定位后已读到新包：定位窗口结束，后续流末按正常播放完毕处理。
                if (_seekPending)
                    _seekPending = false;

                // 按 TrackIndex 分发
                if (packet.TrackIndex == _videoTrackIndex)
                {
                    try { await _videoPacketQueue.Writer.WriteAsync(packet, internalCt); }
                    catch (OperationCanceledException) { packet.Dispose(); throw; }
                    catch (ChannelClosedException) { packet.Dispose(); throw; }
                }
                else if (packet.TrackIndex == _audioTrackIndex)
                {
                    try { await _audioPacketQueue.Writer.WriteAsync(packet, internalCt); }
                    catch (OperationCanceledException) { packet.Dispose(); throw; }
                    catch (ChannelClosedException) { packet.Dispose(); throw; }
                }
                else
                {
                    // 字幕或其他轨道
                    if (!_subtitlePacketQueue.TryEnqueue(packet))
                        packet.Dispose(); // 队列满，丢弃包防泄漏
                }

                // 检查是否达到 Ready 阈值（仅首次通知）
                if (CheckReady())
                {
                    readyTcs.TrySetResult(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 会话停止或定位重启不是媒体流末，通道保持开放，由消费管线按自身令牌退出。
            readyTcs.TrySetCanceled(internalCt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "缓冲管理器读取异常");
            // 读线程已死、不会再有数据：队列必须 Complete，否则消费管线在空通道上永久等待。
            // Complete 幂等（TryComplete），与正常流结束路径共用；错误本身经 ReaderFaulted 上报。
            Complete();
            // 故障通知先于启动任务失败完成：await StartAsync 的调用方观察到失败时，
            // 订阅方必已收到 ReaderFaulted（否则调用方在事件送达前读状态会看到过期状态）。
            // 订阅者异常隔离吞入日志：不得截断其后的故障上报，也不得让读线程带着订阅者异常收场。
            try
            {
                ReaderFaulted?.Invoke(this, ex);
            }
            catch (Exception handlerEx)
            {
                _logger.LogError(handlerEx, "ReaderFaulted 订阅者异常已隔离");
            }
            readyTcs.TrySetException(ex);
        }
    }

    private bool CheckReady()
    {
        lock (_stateLock)
        {
            if (_isReady)
                return false; // 已 Ready，不再重复通知

            // Ready 条件：缓冲时长达到阈值，或无时长信息但有字节（某些容器无 Duration）
            if (_bufferedDuration >= _readyThreshold
                || (_bufferedDuration == TimeSpan.Zero && _bufferedBytes > 0))
            {
                _state = BufferState.Ready;
                _isReady = true;
                OnBufferProgressChanged();
                return true;
            }

            return false;
        }
    }

    private void OnBufferProgressChanged()
    {
        BufferProgressEventArgs args;
        lock (_stateLock)
        {
            var progress = _targetDuration > TimeSpan.Zero
                ? Math.Min(1.0f, (float)(_bufferedDuration / _targetDuration))
                : 1.0f;

            args = new BufferProgressEventArgs(_state, _bufferedDuration, _bufferedBytes, progress);
        }

        BufferProgressChanged?.Invoke(this, args);
    }
}
