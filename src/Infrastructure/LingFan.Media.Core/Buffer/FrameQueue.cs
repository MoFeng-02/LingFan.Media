using System.Threading.Channels;

namespace LingFan.Media.Core;

/// <summary>
/// 视频帧队列。Decoder -> Renderer 之间的有界缓冲区，持有帧的所有权。
/// </summary>
/// <remarks>
/// <para>线程安全：使用 <see cref="System.Threading.Channels.Channel{T}"/> 实现。</para>
/// <para>统计账簿（字节/时间戳）由独立锁保护，通道读写不在锁内；账簿是准入判定的 advisory 依据。</para>
/// <para>所有权转移：Enqueue 时所有权从生产者转移到队列，Dequeue 时从队列转移到消费者。</para>
/// <para>Clear 时 Dispose 所有帧，防止 GPU 资源泄漏。</para>
/// <para>三重限制：Capacity（帧数）+ MaxDuration（时长）+ MaxBytes（字节，按真实像素格式计费）。</para>
/// <para>headless 优先默认：内存有界、可预测（见 <see cref="_defaultCapacity"/> 等）。有头播放如需更大前向缓冲，构造时显式传参覆盖。</para>
/// </remarks>
public sealed class FrameQueue
{
    // headless 优先默认：内存有界。4K 软解单帧（YUV420P）约等于12MB、BGRA32约等于33MB，
    // 故 Capacity 决定 in-flight 上限、MaxBytes 作为大帧安全网。
    private const int _defaultCapacity = 8;                 // 大于等于 VideoPipeline.TargetDepth(6)，前向缓冲可维持
    private static readonly TimeSpan _defaultMaxDuration = TimeSpan.FromSeconds(2);
    private const long _defaultMaxBytes = 96 * 1024 * 1024L; // 8 x 4K-YUV(约等于12MB)，覆盖 Capacity；4K-BGRA 经此限到 ~2 帧

    private Channel<VideoFrame> _channel;
    private readonly int _capacity;
    private readonly TimeSpan _maxDuration;
    private readonly long _maxBytes;

    private long _totalBytes;
    private TimeSpan _firstTimestamp;
    private TimeSpan _lastTimestamp;
    private bool _hasTimestamps;

    // 账簿锁：多生产者/多消费者并发记账时保证加减与时间戳更新的原子性。
    // 只保护统计字段，不包裹通道操作（通道自身线程安全，包裹会引入不必要的串行化）。
    private readonly object _statsLock = new();
    // 账簿世代：Clear/Reset 归零时自增。入队记账续体（写入成功后才提交）携带写入前快照的世代，
    // 提交时世代已变（期间发生 Clear/Reset）则丢弃——否则被清掉的帧的记账迟到落地，统计永久虚增，
    // 排空的队列被误判满而永久拒收。
    private long _statsGeneration;

    /// <summary>
    /// 初始化 <see cref="FrameQueue"/> 的新实例。
    /// </summary>
    /// <param name="capacity">最大容量（帧数），默认 <see cref="_defaultCapacity"/>（headless 优先，8 帧）。</param>
    /// <param name="maxDuration">最大缓冲时长，默认 2 秒。</param>
    /// <param name="maxBytes">最大缓冲字节数（按真实像素格式计费），默认 96MB。</param>
    public FrameQueue(
        int capacity = _defaultCapacity,
        TimeSpan? maxDuration = null,
        long? maxBytes = null)
    {
        _capacity = capacity;
        _maxDuration = maxDuration ?? _defaultMaxDuration;
        _maxBytes = maxBytes ?? _defaultMaxBytes;

        // SingleReader 必须为 false：除呈现线程外，定位复位与释放路径也会从读端取帧
        //（Clear/Reset/Peek），超时分支下两者可能并发。
        _channel = Channel.CreateBounded<VideoFrame>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
    }

    /// <summary>当前队列长度。</summary>
    public int Count => _channel.Reader.Count;

    /// <summary>
    /// 队列是否已完成（生产者已调用 <see cref="Complete"/> 且所有帧已排空）。
    /// 供消费者判断「生产者结束 + 队列空」以收尾。
    /// </summary>
    public bool IsCompleted => _channel.Reader.Completion.IsCompleted;

    /// <summary>最大容量（帧数）。</summary>
    public int Capacity => _capacity;

    /// <summary>最大缓冲时长。</summary>
    public TimeSpan MaxDuration => _maxDuration;

    /// <summary>最大缓冲字节数。</summary>
    public long MaxBytes => _maxBytes;

    /// <summary>
    /// 入队（满时异步等待）。
    /// 所有权从生产者转移到队列。
    /// </summary>
    public async ValueTask EnqueueAsync(VideoFrame frame, CancellationToken ct = default)
    {
        // 先快照计费值：写入成功后帧即归消费者，可能随即被出队并归还池复用，
        // 故不得在写入后再读帧字段。
        long bytes = FrameByteSize(frame.Format, frame.Width, frame.Height);
        TimeSpan timestamp = frame.Timestamp;
        long generation = Volatile.Read(ref _statsGeneration);
        // 时长/字节 advisory 上限对生产路径同样生效（与 TryEnqueue 的 IsFull 同口径）：
        // 容量背压由 WriteAsync 的 Wait 模式承担，此处仅等时长/字节超限被消费者排空。
        // 消费者持续取走即收敛；取消经 ct 抛出由调用方归还帧。
        while (IsOverAdvisoryLimits())
            await Task.Delay(1, ct).ConfigureAwait(false);
        await _channel.Writer.WriteAsync(frame, ct);
        // 写入成功才记账：取消/通道关闭抛出时不得留下虚增的字节与时间戳。
        CommitEnqueueStats(bytes, timestamp, generation);
    }

    /// <summary>
    /// 尝试入队（非阻塞，满时返回 false）。
    /// 所有权转移（入队成功时）。
    /// </summary>
    public bool TryEnqueue(VideoFrame frame)
    {
        if (IsFull())
            return false;

        // 写前快照（与 EnqueueAsync 同口径）：写入成功后帧即归消费者，可能被并发出队复用，
        // 写后再读帧字段会读到回收后的垃圾值。
        long bytes = FrameByteSize(frame.Format, frame.Width, frame.Height);
        TimeSpan timestamp = frame.Timestamp;
        long generation = Volatile.Read(ref _statsGeneration);
        if (_channel.Writer.TryWrite(frame))
        {
            CommitEnqueueStats(bytes, timestamp, generation);
            return true;
        }

        return false;
    }

    /// <summary>
    /// 异步出队（空时异步等待）。
    /// 所有权从队列转移到消费者。
    /// </summary>
    public async ValueTask<VideoFrame> DequeueAsync(CancellationToken ct = default)
    {
        var frame = await _channel.Reader.ReadAsync(ct);
        UpdateStatsOnDequeue(frame);
        return frame;
    }

    /// <summary>
    /// 尝试出队（非阻塞）。
    /// 所有权转移（出队成功时）。
    /// </summary>
    public bool TryDequeue(out VideoFrame? frame)
    {
        if (_channel.Reader.TryRead(out var f))
        {
            UpdateStatsOnDequeue(f);
            frame = f;
            return true;
        }

        frame = null;
        return false;
    }

    /// <summary>
    /// 查看队首帧（不移除）。无帧时返回 null。
    /// </summary>
    public VideoFrame? Peek()
    {
        return _channel.Reader.TryPeek(out var frame) ? frame : null;
    }

    /// <summary>
    /// 清空队列并 Dispose 所有帧。
    /// </summary>
    /// <param name="pool">帧对象池（可为 null = Dispose 帧而非归还到池）。</param>
    public void Clear(IFramePool<VideoFrame>? pool = null)
    {
        while (_channel.Reader.TryRead(out var frame))
        {
            if (pool != null)
                pool.Return(frame);
            else
                frame.Dispose();
        }

        lock (_statsLock)
        {
            _totalBytes = 0;
            _firstTimestamp = TimeSpan.Zero;
            _lastTimestamp = TimeSpan.Zero;
            _hasTimestamps = false;
            _statsGeneration++;
        }
    }

    /// <summary>
    /// 标记队列完成（流结束），解除所有阻塞。
    /// </summary>
    public void Complete()
    {
        _channel.Writer.TryComplete();
    }

    /// <summary>
    /// 重置队列。将已 Complete 的队列恢复为可写入状态。
    /// 用于 Seek after stream end / 重播（Ended->Playing）场景：流结束后队列完成，重置以重新填充。
    /// </summary>
    /// <param name="pool">帧对象池（可为 null = Dispose 残留帧而非归还）。</param>
    /// <remarks>
    /// 必须 Pool-aware：残留帧归还到池而非 Dispose，否则重播/多次 Seek 会持续消耗池容量直至饿死
    /// （帧池 maxSize=16，多次 Reset 直接 Dispose 会令后续解码无帧可取）。
    /// </remarks>
    public void Reset(IFramePool<VideoFrame>? pool = null)
    {
        // 丢弃并归还所有残留帧（队列可能已 Complete）
        while (_channel.Reader.TryRead(out var frame))
        {
            if (pool != null)
                pool.Return(frame);
            else
                frame.Dispose();
        }

        // 重建有界通道，恢复可写状态
        _channel = Channel.CreateBounded<VideoFrame>(new BoundedChannelOptions(_capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });

        lock (_statsLock)
        {
            _totalBytes = 0;
            _firstTimestamp = TimeSpan.Zero;
            _lastTimestamp = TimeSpan.Zero;
            _hasTimestamps = false;
            _statsGeneration++;
        }
    }

    private bool IsFull()
    {
        if (Count >= _capacity)
            return true;

        return IsOverAdvisoryLimits();
    }

    // 时长/字节 advisory 上限判定（不含容量）：供 IsFull 与 EnqueueAsync 的生产背压共用同一口径。
    private bool IsOverAdvisoryLimits()
    {
        lock (_statsLock)
        {
            if (_hasTimestamps && (_lastTimestamp - _firstTimestamp) >= _maxDuration)
                return true;

            // 瞬态负值按 0 计：入队记账晚于通道写入，消费者可能先扣减（见 UpdateStatsOnDequeue）。
            if (Math.Max(0, _totalBytes) >= _maxBytes)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 按真实像素格式估算单帧字节数（用于 <see cref="_totalBytes"/> 账簿，使 <see cref="_maxBytes"/> 表示真实内存）。
    /// YUV420P/NV12/NV21 为 1.5 字节/像素，P010/YUV420P10 为 3 字节/像素（10-bit），其余取 4 字节/像素近似。
    /// </summary>
    private static long FrameByteSize(LingFan.Media.Abstractions.PixelFormat format, int width, int height)
    {
        long pixels = (long)width * height;
        return format switch
        {
            LingFan.Media.Abstractions.PixelFormat.BGRA32 or LingFan.Media.Abstractions.PixelFormat.RGBA32 => pixels * 4,
            LingFan.Media.Abstractions.PixelFormat.RGB24 => pixels * 3,
            LingFan.Media.Abstractions.PixelFormat.YUV420P or LingFan.Media.Abstractions.PixelFormat.NV12 or LingFan.Media.Abstractions.PixelFormat.NV21 => pixels * 3 / 2,
            LingFan.Media.Abstractions.PixelFormat.P010 or LingFan.Media.Abstractions.PixelFormat.YUV420P10 => pixels * 3,
            _ => pixels * 4
        };
    }

    private void CommitEnqueueStats(long bytes, TimeSpan timestamp, long generation)
    {
        lock (_statsLock)
        {
            // 世代已变（写入后发生 Clear/Reset）：该帧已被清掉，记账迟到落地会永久虚增，丢弃。
            if (generation != _statsGeneration)
                return;
            _totalBytes += bytes;

            if (!_hasTimestamps)
            {
                _firstTimestamp = timestamp;
                _hasTimestamps = true;
            }

            _lastTimestamp = timestamp;
        }
    }

    private void UpdateStatsOnDequeue(VideoFrame frame)
    {
        long bytes = FrameByteSize(frame.Format, frame.Width, frame.Height);
        lock (_statsLock)
        {
            // 允许瞬态负值：入队记账在通道写入成功之后，消费者可能先于生产者完成扣减。
            // 钳位放在读取侧（IsFull）；在写侧抹平负值会把「先扣后加」的时序差变成永久虚增，
            // 令排空的队列被误判满而永久拒收。
            _totalBytes -= bytes;

            // 更新首帧时间戳
            if (_channel.Reader.TryPeek(out var next))
            {
                _firstTimestamp = next.Timestamp;
            }
            else
            {
                _hasTimestamps = false;
            }
        }
    }
}
