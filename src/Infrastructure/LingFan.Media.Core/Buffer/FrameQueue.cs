namespace LingFan.Media.Core;

/// <summary>
/// 视频帧队列。Decoder -> Renderer 之间的有界缓冲区，持有帧的所有权。
/// </summary>
/// <remarks>
/// <para>线程安全：内部 FIFO、统计账簿与完成状态由同一把锁保护；等待空间/数据在锁外异步等待，
/// 入队、出队、记账、Clear、Reset 与 Complete 彼此线性化。</para>
/// <para>所有权转移：Enqueue 时所有权从生产者转移到队列，Dequeue 时从队列转移到消费者。</para>
/// <para>Clear/Reset 时归还或 Dispose 所有残留帧，防止 GPU 资源泄漏。</para>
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

    private readonly BoundedFrameBuffer<VideoFrame> _buffer;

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
        _buffer = new BoundedFrameBuffer<VideoFrame>(
            capacity,
            maxDuration ?? _defaultMaxDuration,
            maxBytes ?? _defaultMaxBytes,
            static frame => FrameByteSize(frame.Format, frame.Width, frame.Height),
            static frame => frame.Timestamp);
    }

    /// <summary>当前队列长度。</summary>
    public int Count => _buffer.Count;

    /// <summary>
    /// 队列是否已完成（生产者已调用 <see cref="Complete"/> 且所有帧已排空）。
    /// 供消费者判断「生产者结束 + 队列空」以收尾。
    /// </summary>
    public bool IsCompleted => _buffer.IsCompleted;

    /// <summary>最大容量（帧数）。</summary>
    public int Capacity => _buffer.Capacity;

    /// <summary>最大缓冲时长。</summary>
    public TimeSpan MaxDuration => _buffer.MaxDuration;

    /// <summary>最大缓冲字节数。</summary>
    public long MaxBytes => _buffer.MaxBytes;

    /// <summary>
    /// 入队（满时异步等待）。
    /// 所有权从生产者转移到队列。
    /// </summary>
    /// <remarks>
    /// 时长/字节上限对异步生产路径与 <see cref="TryEnqueue"/> 同口径：已缓冲量达到任一上限即等待消费者排空。
    /// 取消或队列已完成时抛出，帧所有权留在调用方且不记账。
    /// </remarks>
    public ValueTask EnqueueAsync(VideoFrame frame, CancellationToken ct = default) =>
        _buffer.EnqueueAsync(frame, ct);

    /// <summary>
    /// 尝试入队（非阻塞，满或已完成时返回 false）。
    /// 所有权转移（入队成功时）。
    /// </summary>
    public bool TryEnqueue(VideoFrame frame) => _buffer.TryEnqueue(frame);

    /// <summary>
    /// 异步出队（空时异步等待）。
    /// 所有权从队列转移到消费者。
    /// </summary>
    /// <remarks>队列已完成且无残留帧时抛出 <see cref="System.Threading.Channels.ChannelClosedException"/>。</remarks>
    public ValueTask<VideoFrame> DequeueAsync(CancellationToken ct = default) =>
        _buffer.DequeueAsync(ct);

    /// <summary>
    /// 尝试出队（非阻塞）。
    /// 所有权转移（出队成功时）。
    /// </summary>
    public bool TryDequeue(out VideoFrame? frame) => _buffer.TryDequeue(out frame);

    /// <summary>
    /// 查看队首帧（不移除）。无帧时返回 null。
    /// </summary>
    public VideoFrame? Peek() => _buffer.Peek();

    /// <summary>
    /// 清空队列并 Dispose 所有帧。
    /// </summary>
    /// <param name="pool">帧对象池（可为 null = Dispose 帧而非归还到池）。</param>
    public void Clear(IFramePool<VideoFrame>? pool = null) => _buffer.Clear(pool);

    /// <summary>
    /// 标记队列完成（流结束），解除所有阻塞。
    /// </summary>
    /// <remarks>等待空间的生产者与等待数据的消费者按 ChannelClosedException 语义失败；残留帧仍可出队直到排空。</remarks>
    public void Complete() => _buffer.Complete();

    /// <summary>
    /// 重置队列。将已 Complete 的队列恢复为可写入状态。
    /// 用于 Seek after stream end / 重播（Ended->Playing）场景：流结束后队列完成，重置以重新填充。
    /// </summary>
    /// <param name="pool">帧对象池（可为 null = Dispose 残留帧而非归还）。</param>
    /// <remarks>
    /// 必须 Pool-aware：残留帧归还到池而非 Dispose，否则重播/多次 Seek 会持续消耗池容量直至饿死
    /// （帧池 maxSize=16，多次 Reset 直接 Dispose 会令后续解码无帧可取）。
    /// 残留帧清空、账簿归零与重新开放入队在同一同步边界内完成，等待中的生产者/消费者被唤醒后按新状态继续。
    /// </remarks>
    public void Reset(IFramePool<VideoFrame>? pool = null) => _buffer.Reset(pool);

    /// <summary>
    /// 按真实像素格式估算单帧字节数（用于字节账簿，使 <see cref="MaxBytes"/> 表示真实内存）。
    /// YUV420P/NV12/NV21 为 1.5 字节/像素，P010/YUV420P10 为 3 字节/像素（10-bit），其余取 4 字节/像素近似。
    /// </summary>
    private static long FrameByteSize(PixelFormat format, int width, int height)
    {
        long pixels = (long)width * height;
        return format switch
        {
            PixelFormat.BGRA32 or PixelFormat.RGBA32 => pixels * 4,
            PixelFormat.RGB24 => pixels * 3,
            PixelFormat.YUV420P or PixelFormat.NV12 or PixelFormat.NV21 => pixels * 3 / 2,
            PixelFormat.P010 or PixelFormat.YUV420P10 => pixels * 3,
            _ => pixels * 4
        };
    }
}
