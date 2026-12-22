using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Channels;

namespace LingFan.Media.Backends.VLCNative.Demuxer;

// VLCNativeDemuxer 的 AudioRelease 职责段（部分类，由 VLCNativeDemuxer.cs 按职责拆分，编译期等价）。
// 字段与核心编排（ctor/Open/ReadPacket/Seek/Close/Dispose）在主文件；VLC 回调式帧交付适配为拉取式接口。
internal sealed partial class VLCNativeDemuxer
{
    private void EnsureAudioReleaseStarted()
    {
        if (_audioReleaseTask is { IsCompleted: false }) return;
        lock (_audioReleaseLock)
        {
            if (_audioReleaseTask is { IsCompleted: false }) return;
            // 只启动释放线程，不清空抖动缓冲：首包在启动前已入队，清空会丢掉它。
            StartAudioReleaseLocked();
        }
    }

    private void RestartAudioRelease()
    {
        lock (_audioReleaseLock)
        {
            StopAudioReleaseLocked();
            StartAudioReleaseLocked();
        }
    }

    /// <summary>起一个新释放线程。调用方必须持有 <see cref="_audioReleaseLock"/>。</summary>
    private void StartAudioReleaseLocked()
    {
        _audioReleaseCts?.Dispose();
        _audioReleaseCts = new CancellationTokenSource();
        var ct = _audioReleaseCts.Token;
        _audioReleaseTask = Task.Run(() => AudioReleaseLoop(ct), ct);
    }

    /// <summary>取消并等待释放线程、释放令牌源、置空字段并清空抖动缓冲。调用方必须持有 <see cref="_audioReleaseLock"/>。</summary>
    /// <remarks>
    /// 重启与关闭共用此序列并互斥：令牌源被并发释放后，释放线程在令牌上注册回调（通道写入与延时）
    /// 会抛 <see cref="ObjectDisposedException"/>，使任务 faulted、线程静默死亡。等待用带超时的同步等待，
    /// 锁内不 await；释放线程不取本锁，故等待不会死锁。释放线程可能因音频通道满而挂在 WriteAsync 上，
    /// 取消令牌会立即中止该等待，因此背压不会把有界等待拖成无限等待。
    /// </remarks>
    private void StopAudioReleaseLocked()
    {
        var cts = _audioReleaseCts;
        var task = _audioReleaseTask;
        _audioReleaseCts = null;
        _audioReleaseTask = null;

        try { cts?.Cancel(); } catch { }
        try { task?.Wait(TimeSpan.FromMilliseconds(AudioReleaseDrainTimeoutMs)); } catch { }
        try { cts?.Dispose(); } catch { }
        while (_audioJitter.TryDequeue(out var p)) p.Dispose();
    }

    private async Task AudioReleaseLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_audioJitter.TryDequeue(out var pkt))
                {
                    // 音频通道为 Wait 背压：通道满时在此等待容量，不丢包；
                    // 取消、关闭或完成通道会让写入抛出，此时尚未转交的包必须释放。
                    bool transferred = false;
                    try
                    {
                        await _audioChannel.Writer.WriteAsync(pkt, ct);
                        transferred = true;
                    }
                    catch (ChannelClosedException)
                    {
                        break;
                    }
                    finally
                    {
                        if (!transferred) pkt.Dispose();
                    }
                }
                else if (Volatile.Read(ref _terminationState) != 0)
                {
                    // 播放结束或出错且抖动缓冲已排空：完成视频与音频通道，
                    // ReadPacketAsync 取完残留后返回 null 或按已登记的错误抛出。
                    CompleteFrameChannels();
                    break;
                }
                else
                {
                    await Task.Delay(2, ct); // 缓冲暂空：短暂让出，等待生产者
                }
            }
        }
        catch (OperationCanceledException) { }
        // 令牌源被并发释放后，在令牌上注册回调会抛 ObjectDisposedException；此属取消路径的收尾，
        // 不得逃逸成 faulted 任务，否则释放线程静默死亡、音频抖动缓冲不再被释放。
        catch (ObjectDisposedException) { }
        finally
        {
            while (_audioJitter.TryDequeue(out var leftover)) leftover.Dispose();
        }
    }
}
