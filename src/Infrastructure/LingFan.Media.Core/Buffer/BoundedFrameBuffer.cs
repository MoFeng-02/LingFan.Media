using System.Threading.Channels;

namespace LingFan.Media.Core;

/// <summary>
/// 有界帧缓冲的同步核心：单把锁保护内部 FIFO、统计账簿与完成状态，
/// 等待空间/数据通过锁内取得的信号任务在锁外异步等待。
/// </summary>
/// <remarks>
/// <para>入队、出队、记账、Clear、Reset、Complete 共享同一把锁并线性化：
/// 帧要么在 Clear/Reset 前入队并被清走，要么在其后入队并计入当前账簿；
/// 不存在写入已废弃通道或入队却未记账的窗口。</para>
/// <para>锁内不执行 await，也不调用帧池或帧释放等外部代码。被唤醒的等待者在锁外继续，
/// 重新加锁后循环复检条件；Clear/Reset 唤醒两侧等待者重新判定，Complete 使等待者按
/// <see cref="ChannelClosedException"/> 语义失败。</para>
/// <para>计费值与时间戳在入队时随条目快照；出队时按条目快照扣减并用下一个条目的时间戳更新队首，
/// 所有权转移后不再读取帧字段。</para>
/// </remarks>
internal sealed class BoundedFrameBuffer<T> where T : class, IDisposable
{
    private readonly record struct Entry(T Item, long Bytes, TimeSpan Timestamp);

    private readonly Queue<Entry> _items = new();
    private readonly int _capacity;
    private readonly TimeSpan _maxDuration;
    private readonly long _maxBytes;
    private readonly Func<T, long> _measureBytes;
    private readonly Func<T, TimeSpan> _readTimestamp;
    private readonly object _gate = new();

    private long _totalBytes;
    private TimeSpan _firstTimestamp;
    private TimeSpan _lastTimestamp;
    private bool _hasTimestamps;
    private bool _completed;

    // 等待信号：只有存在等待者时状态变化才换新并完成旧任务，避免热路径上每次操作都分配。
    private TaskCompletionSource _spaceSignal = NewSignal();
    private TaskCompletionSource _dataSignal = NewSignal();
    private bool _hasSpaceWaiter;
    private bool _hasDataWaiter;

    public BoundedFrameBuffer(
        int capacity,
        TimeSpan maxDuration,
        long maxBytes,
        Func<T, long> measureBytes,
        Func<T, TimeSpan> readTimestamp)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _maxDuration = maxDuration;
        _maxBytes = maxBytes;
        _measureBytes = measureBytes;
        _readTimestamp = readTimestamp;
    }

    /// <summary>当前缓冲的帧数。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
                return _items.Count;
        }
    }

    /// <summary>生产者已 Complete 且所有帧已排空时为 true。</summary>
    public bool IsCompleted
    {
        get
        {
            lock (_gate)
                return _completed && _items.Count == 0;
        }
    }

    public int Capacity => _capacity;
    public TimeSpan MaxDuration => _maxDuration;
    public long MaxBytes => _maxBytes;

    /// <summary>尝试入队；已完成或已满时返回 false，帧所有权留在调用方。</summary>
    public bool TryEnqueue(T item)
    {
        ArgumentNullException.ThrowIfNull(item);
        lock (_gate)
        {
            if (_completed || IsFullLocked())
                return false;
            EnqueueLocked(item);
            return true;
        }
    }

    /// <summary>入队；已满时在锁外等待空间，取消时不入队也不记账。</summary>
    public async ValueTask EnqueueAsync(T item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ct.ThrowIfCancellationRequested();
        while (true)
        {
            Task waitTask;
            lock (_gate)
            {
                if (_completed)
                    throw new ChannelClosedException();
                if (!IsFullLocked())
                {
                    // 等待期间可能已被取消：提交前复检，保证取消的入队不落地也不记账。
                    ct.ThrowIfCancellationRequested();
                    EnqueueLocked(item);
                    return;
                }

                _hasSpaceWaiter = true;
                waitTask = _spaceSignal.Task;
            }

            await WaitForSignalAsync(waitTask, ct).ConfigureAwait(false);
        }
    }

    /// <summary>尝试出队；队列为空时返回 false。</summary>
    public bool TryDequeue(out T? item)
    {
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                item = null;
                return false;
            }

            item = DequeueLocked();
            return true;
        }
    }

    /// <summary>出队；队列为空且未完成时在锁外等待数据，完成后抛 ChannelClosedException。</summary>
    public async ValueTask<T> DequeueAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task waitTask;
            lock (_gate)
            {
                if (_items.Count > 0)
                    return DequeueLocked();
                if (_completed)
                    throw new ChannelClosedException();

                _hasDataWaiter = true;
                waitTask = _dataSignal.Task;
            }

            await WaitForSignalAsync(waitTask, ct).ConfigureAwait(false);
        }
    }

    /// <summary>查看队首帧（不移除）；为空时返回 null。</summary>
    public T? Peek()
    {
        lock (_gate)
            return _items.Count > 0 ? _items.Peek().Item : null;
    }

    /// <summary>清空帧与账簿，保持完成状态不变。</summary>
    public void Clear(IFramePool<T>? pool = null)
    {
        List<T> drained;
        lock (_gate)
        {
            drained = DrainItemsLocked();
            ResetStatsLocked();
            SignalSpaceLocked();
            SignalDataLocked();
        }

        ReleaseDrained(drained, pool);
    }

    /// <summary>清空帧与账簿并恢复可写入状态。</summary>
    public void Reset(IFramePool<T>? pool = null)
    {
        List<T> drained;
        lock (_gate)
        {
            drained = DrainItemsLocked();
            ResetStatsLocked();
            _completed = false;
            SignalSpaceLocked();
            SignalDataLocked();
        }

        ReleaseDrained(drained, pool);
    }

    /// <summary>标记生产者结束；唤醒两侧等待者，残留帧仍可出队直到排空。</summary>
    public void Complete()
    {
        lock (_gate)
        {
            if (_completed)
                return;
            _completed = true;
            SignalSpaceLocked();
            SignalDataLocked();
        }
    }

    private void EnqueueLocked(T item)
    {
        long bytes = _measureBytes(item);
        TimeSpan timestamp = _readTimestamp(item);
        _items.Enqueue(new Entry(item, bytes, timestamp));
        _totalBytes += bytes;
        if (!_hasTimestamps)
        {
            _firstTimestamp = timestamp;
            _hasTimestamps = true;
        }

        _lastTimestamp = timestamp;
        SignalDataLocked();
    }

    private T DequeueLocked()
    {
        Entry entry = _items.Dequeue();
        _totalBytes -= entry.Bytes;
        if (_items.Count > 0)
            _firstTimestamp = _items.Peek().Timestamp;
        else
            _hasTimestamps = false;
        SignalSpaceLocked();
        return entry.Item;
    }

    private bool IsFullLocked()
    {
        if (_items.Count >= _capacity)
            return true;
        if (_hasTimestamps && (_lastTimestamp - _firstTimestamp) >= _maxDuration)
            return true;
        return _totalBytes >= _maxBytes;
    }

    private List<T> DrainItemsLocked()
    {
        var drained = new List<T>(_items.Count);
        while (_items.Count > 0)
            drained.Add(_items.Dequeue().Item);
        return drained;
    }

    private void ResetStatsLocked()
    {
        _totalBytes = 0;
        _firstTimestamp = TimeSpan.Zero;
        _lastTimestamp = TimeSpan.Zero;
        _hasTimestamps = false;
    }

    private static void ReleaseDrained(List<T> drained, IFramePool<T>? pool)
    {
        foreach (var item in drained)
        {
            if (pool != null)
                pool.Return(item);
            else
                item.Dispose();
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task WaitForSignalAsync(Task signal, CancellationToken ct) =>
        ct.CanBeCanceled ? signal.WaitAsync(ct) : signal;

    private void SignalSpaceLocked()
    {
        if (!_hasSpaceWaiter)
            return;
        _hasSpaceWaiter = false;
        var signal = _spaceSignal;
        _spaceSignal = NewSignal();
        signal.TrySetResult();
    }

    private void SignalDataLocked()
    {
        if (!_hasDataWaiter)
            return;
        _hasDataWaiter = false;
        var signal = _dataSignal;
        _dataSignal = NewSignal();
        signal.TrySetResult();
    }
}
