using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Core;

// BufferManager 的状态控制职责段：Stop/Clear/Complete/ResetQueues。
// 分部成员与主文件字段共享同一实例状态（partial 类，编译期等价）。
public sealed partial class BufferManager
{
// 由播放器（MediaPlayer/管线）在停播、定位、重建时调用的队列与状态复位操作。
    /// <inheritdoc />
    public void Stop()
    {
        _cts.Cancel();
    }

    /// <summary>内部读取任务（供 DisposeAsync join）。</summary>
    internal Task? ReaderTask => _readerTask;

    /// <summary>预读取循环是否已退出（无线程在途）。释放路径据此决定是否可安全关闭解封装器与流。</summary>
    internal bool IsQuiescent => _readerTask is null || _readerTask.IsCompleted;

    /// <inheritdoc />
    /// <remarks>
    /// 「排空队列 + 归零统计」必须在同一把 <c>_stateLock</c> 内完成，且先排空再归零：
    /// 统计由包通道在写入成功/取走时记账，排空逐包扣减，先归零会把统计打成负值；
    /// 若在锁外逐包 Dispose，并发写入可能把刚被清空的队列重新计入统计，统计与队列实际内容脱节。
    /// 排空本身不 await（<c>TryRead</c>），不会造成锁内等待；写入在锁外 await，不会死锁。
    /// </remarks>
    public void Clear()
    {
        lock (_stateLock)
        {
            // 先排空再归零：排空经包通道逐包扣减统计，先归零会让扣减把统计打成负值。
            while (_videoPacketQueue.Reader.TryRead(out var packet))
                packet.Dispose();

            while (_audioPacketQueue.Reader.TryRead(out var packet))
                packet.Dispose();

            _subtitlePacketQueue.Clear();

            _state = BufferState.Empty;
            _bufferedDuration = TimeSpan.Zero;
            _bufferedBytes = 0;
            _isReady = false;
        }

        OnBufferProgressChanged();
    }

    /// <summary>标记队列完成（流结束）。</summary>
    public void Complete()
    {
        _channelsClosed = true;
        _videoPacketQueue.Writer.TryComplete();
        _audioPacketQueue.Writer.TryComplete();
        _subtitlePacketQueue.Complete();
    }

    /// <summary>
    /// 重置所有包队列。用于 Seek after stream end 场景：
    /// 流结束后包队列已 Complete，重建通道以恢复可写状态。
    /// </summary>
    /// <remarks>
    /// <para>纯内存同步操作（无 I/O）。重建视频/音频有界通道，并重置字幕队列与缓冲状态统计。</para>
    /// <para>帧队列（FrameQueue/SampleQueue）不由本管理器持有，由 MediaPlayer 在 Seek 时
    /// 经管线 Flush 清空重置，故此处不处理。</para>
    /// </remarks>
    public void ResetQueues()
    {
        // 终止旧通道写入（幂等）
        _videoPacketQueue.Writer.TryComplete();
        _audioPacketQueue.Writer.TryComplete();

        // 排空并释放旧通道中残留的包（MediaPacket 可能持有原生 _dataOwner，
        // 不释放会泄漏原生引用计数；读取线程已停止，无并发写入，TryRead 非阻塞安全）
        while (_videoPacketQueue.Reader.TryRead(out var vPacket))
            vPacket.Dispose();
        while (_audioPacketQueue.Reader.TryRead(out var aPacket))
            aPacket.Dispose();

        // 重建有界通道（恢复可写，容量与记账口径与原构造一致）
        _videoPacketQueue = new StatTrackedPacketChannel(CreateVideoChannel(), AdjustBufferStats);
        _audioPacketQueue = new StatTrackedPacketChannel(CreateAudioChannel(), AdjustBufferStats);

        // 字幕队列重置（重建通道）
        _subtitlePacketQueue.Reset();

        // 重置缓冲状态
        lock (_stateLock)
        {
            _state = BufferState.Empty;
            _bufferedDuration = TimeSpan.Zero;
            _bufferedBytes = 0;
            _isReady = false;
        }

        OnBufferProgressChanged();
    }

}
