using System.Threading.Channels;

namespace LingFan.Media.Core;

/// <summary>
/// 字幕数据包队列。Demuxer -> SubtitleDecoder 之间的缓冲区。
/// </summary>
/// <remarks>
/// <para>字幕帧（SubtitleFrame）仅含文本和时间戳，无 GPU 资源、无需 Dispose。</para>
/// <para>但字幕数据包（MediaPacket）需要 Dispose，因此队列持有包的所有权。</para>
/// <para>线程安全：使用 <see cref="System.Threading.Channels.Channel{T}"/> 实现。</para>
/// </remarks>
public sealed class SubtitlePacketQueue
{
    private Channel<MediaPacket> _channel;
    private readonly int _capacity;
    private readonly Action<long, TimeSpan>? _onStats;

    /// <summary>
    /// 初始化 <see cref="SubtitlePacketQueue"/> 的新实例。
    /// </summary>
    /// <param name="capacity">最大容量（包数），默认 100。</param>
    public SubtitlePacketQueue(int capacity = 100)
    {
        _capacity = capacity;
        _channel = CreateChannel(capacity);
    }

    /// <summary>初始化带缓冲统计的字幕队列（供 BufferManager 使用）。</summary>
    /// <param name="onStats">统计增量回调（字节, 时长）：写入成功为正，取走为负。</param>
    /// <param name="capacity">最大容量（包数），默认 100。</param>
    internal SubtitlePacketQueue(Action<long, TimeSpan> onStats, int capacity = 100)
    {
        _capacity = capacity;
        _onStats = onStats;
        _channel = Wrap(CreateChannel(capacity));
    }

    private Channel<MediaPacket> Wrap(Channel<MediaPacket> channel)
        => _onStats is null ? channel : new StatTrackedPacketChannel(channel, _onStats);

    /// <summary>当前队列长度。</summary>
    public int Count => _channel.Reader.Count;

    /// <summary>
    /// 入队。所有权从生产者转移到队列。
    /// </summary>
    /// <remarks>
    /// 队列满时返回 false 且不接管所有权——调用方必须据此释放包。
    /// 通道用 Wait 模式而非 DropWrite：DropWrite 下 <c>TryWrite</c> 丢弃仍返回 true，
    /// 调用方无从得知包已被丢弃，包既不进队也不释放。
    /// </remarks>
    /// <param name="packet">待入队的数据包。</param>
    /// <returns>入队成功返回 true；队列满或已完成返回 false。</returns>
    public bool TryEnqueue(MediaPacket packet)
    {
        return _channel.Writer.TryWrite(packet);
    }

    /// <summary>
    /// 尝试出队（非阻塞）。所有权转移到消费者。
    /// </summary>
    public bool TryDequeue(out MediaPacket? packet)
    {
        return _channel.Reader.TryRead(out packet);
    }

    /// <summary>
    /// 清空队列并 Dispose 所有包。
    /// </summary>
    public void Clear()
    {
        while (_channel.Reader.TryRead(out var packet))
        {
            packet.Dispose();
        }
    }

    /// <summary>
    /// 标记队列完成（流结束）。
    /// </summary>
    public void Complete()
    {
        _channel.Writer.TryComplete();
    }

    /// <summary>
    /// 重置队列。将已 Complete 的队列恢复为可写入状态。
    /// 用于 Seek after stream end 场景。
    /// </summary>
    /// <remarks>重置后容量沿用构造时的取值，不退回默认值。</remarks>
    public void Reset()
    {
        while (_channel.Reader.TryRead(out var packet))
            packet.Dispose();

        _channel = Wrap(CreateChannel(_capacity));
    }

    private static Channel<MediaPacket> CreateChannel(int capacity)
    {
        return Channel.CreateBounded<MediaPacket>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });
    }
}
