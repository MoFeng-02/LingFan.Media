using System.Threading.Channels;

namespace LingFan.Media.Core;

/// <summary>
/// 带缓冲统计的包通道包装：写入成功才计入统计，包被取走即扣减，
/// 使统计始终等于通道内实际包量（「当前已缓存」语义）。
/// </summary>
/// <remarks>
/// <para>计费值在写入前快照：写入成功后包即归消费者，可能随即被取走并释放，
/// 故不得在写入后再读包字段。写入失败（取消/通道关闭/队满）不计入，无需回滚。</para>
/// <para>统计回调在通道操作内同步执行；回调方须自行保证线程安全与锁序（回调是叶子操作）。</para>
/// <para>其余读写语义（背压、完成、计数）原样委托内层通道。</para>
/// </remarks>
internal sealed class StatTrackedPacketChannel : Channel<MediaPacket>
{
    private readonly Channel<MediaPacket> _inner;

    /// <summary>初始化包装通道。</summary>
    /// <param name="inner">被包装的真实通道。</param>
    /// <param name="onStats">统计增量回调（字节, 时长）：写入成功为正，取走为负。</param>
    public StatTrackedPacketChannel(Channel<MediaPacket> inner, Action<long, TimeSpan> onStats)
    {
        _inner = inner;
        Reader = new TrackedReader(inner.Reader, onStats);
        Writer = new TrackedWriter(inner.Writer, onStats);
    }

    /// <summary>写入前快照计费值：字节恒计，时长仅正值计入（与缓冲就绪判定同口径）。</summary>
    private static (long Bytes, TimeSpan Duration) Snapshot(MediaPacket packet)
        => (packet.Data.Length, packet.Duration > TimeSpan.Zero ? packet.Duration : TimeSpan.Zero);

    private sealed class TrackedReader : ChannelReader<MediaPacket>
    {
        private readonly ChannelReader<MediaPacket> _inner;
        private readonly Action<long, TimeSpan> _onStats;

        public TrackedReader(ChannelReader<MediaPacket> inner, Action<long, TimeSpan> onStats)
        {
            _inner = inner;
            _onStats = onStats;
        }

        public override bool CanCount => _inner.CanCount;

        public override int Count => _inner.Count;

        public override bool CanPeek => _inner.CanPeek;

        public override Task Completion => _inner.Completion;

        public override bool TryRead(out MediaPacket item)
        {
            if (!_inner.TryRead(out MediaPacket? taken))
            {
                item = default!;
                return false;
            }
            item = taken;
            // 取走即扣减：此刻包仍归通道所有，字段可读；返回后消费者可能立即释放。
            _onStats(-item.Data.Length, item.Duration > TimeSpan.Zero ? -item.Duration : TimeSpan.Zero);
            return true;
        }

        public override bool TryPeek(out MediaPacket item)
        {
            if (_inner.TryPeek(out MediaPacket? peeked))
            {
                item = peeked;
                return true;
            }
            item = default!;
            return false;
        }

        public override ValueTask<MediaPacket> ReadAsync(CancellationToken cancellationToken = default)
        {
            ValueTask<MediaPacket> task = _inner.ReadAsync(cancellationToken);
            if (task.IsCompletedSuccessfully)
            {
                MediaPacket item = task.Result;
                _onStats(-item.Data.Length, item.Duration > TimeSpan.Zero ? -item.Duration : TimeSpan.Zero);
                return task;
            }
            return Awaited(this, task);
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default)
            => _inner.WaitToReadAsync(cancellationToken);

        private static async ValueTask<MediaPacket> Awaited(TrackedReader reader, ValueTask<MediaPacket> task)
        {
            MediaPacket item = await task.ConfigureAwait(false);
            reader._onStats(-item.Data.Length, item.Duration > TimeSpan.Zero ? -item.Duration : TimeSpan.Zero);
            return item;
        }
    }

    private sealed class TrackedWriter : ChannelWriter<MediaPacket>
    {
        private readonly ChannelWriter<MediaPacket> _inner;
        private readonly Action<long, TimeSpan> _onStats;

        public TrackedWriter(ChannelWriter<MediaPacket> inner, Action<long, TimeSpan> onStats)
        {
            _inner = inner;
            _onStats = onStats;
        }

        public override bool TryWrite(MediaPacket item)
        {
            (long bytes, TimeSpan duration) = Snapshot(item);
            if (!_inner.TryWrite(item))
                return false;
            _onStats(bytes, duration);
            return true;
        }

        public override ValueTask WriteAsync(MediaPacket item, CancellationToken cancellationToken = default)
        {
            (long bytes, TimeSpan duration) = Snapshot(item);
            ValueTask task = _inner.WriteAsync(item, cancellationToken);
            if (task.IsCompletedSuccessfully)
            {
                _onStats(bytes, duration);
                return task;
            }
            return Awaited(this, task, bytes, duration);
        }

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => _inner.WaitToWriteAsync(cancellationToken);

        public override bool TryComplete(Exception? error = null) => _inner.TryComplete(error);

        private static async ValueTask Awaited(TrackedWriter writer, ValueTask task, long bytes, TimeSpan duration)
        {
            await task.ConfigureAwait(false);
            writer._onStats(bytes, duration);
        }
    }
}
