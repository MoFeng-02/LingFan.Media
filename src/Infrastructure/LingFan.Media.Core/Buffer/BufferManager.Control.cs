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

    /// <inheritdoc />
    /// <remarks>
    /// 「归零统计 + 排空队列」必须在同一把 <c>_stateLock</c> 内完成：读取线程累加
    /// <c>_bufferedDuration</c>/<c>_bufferedBytes</c> 与判定就绪都在同一把锁内，
    /// 若在锁外逐包 Dispose，读线程可能把刚被清空的队列重新计入统计，统计与队列实际内容脱节。
    /// 排空本身不 await（<c>TryRead</c>），不会造成锁内等待；读线程的写入在锁外 await，不会死锁。
    /// </remarks>
    public void Clear()
    {
        lock (_stateLock)
        {
            _state = BufferState.Empty;
            _bufferedDuration = TimeSpan.Zero;
            _bufferedBytes = 0;
            _isReady = false;

            // 清空并 Dispose 所有包
            while (_videoPacketQueue.Reader.TryRead(out var packet))
                packet.Dispose();

            while (_audioPacketQueue.Reader.TryRead(out var packet))
                packet.Dispose();

            _subtitlePacketQueue.Clear();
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

        // 重建有界通道（恢复可写，参数与原构造一致）
        // 队列容量须能容纳「整段媒体」的包（硬件解码器输出缓冲池建立存在显著延迟，
        // 期间视频解码器 0 帧产出、DecodeLoop 暂停消费；若队列容量太小，demuxer 会因 WriteAsync
        // 阻塞而停止读包 -> 视频包断供 -> 解码器无输入 -> 永久 0 帧。大容量让 demuxer 持续读完整文件，
        // 视频解码器恢复输出时随要随有。内存：视频 1024x均值帧大小（~30MB 上限）、音频 4096x~0.4KB）。
        _videoPacketQueue = Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(1024)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        _audioPacketQueue = Channel.CreateBounded<MediaPacket>(
            new BoundedChannelOptions(4096)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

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
