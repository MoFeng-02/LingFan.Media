namespace LingFan.Media.Core;

/// <summary>
/// 音频帧队列。Decoder -> AudioOutput 之间的有界缓冲区，持有帧的所有权。
/// </summary>
/// <remarks>
/// <para>与 <see cref="FrameQueue"/> 类似，但存放 <see cref="AudioFrame"/>。</para>
/// <para>关键区别：音频不丢帧（丢帧会导致声音断裂）。</para>
/// <para>线程安全：内部 FIFO、统计账簿与完成状态由同一把锁保护；等待空间/数据在锁外异步等待，
/// 入队、出队、记账、Clear、Reset 与 Complete 彼此线性化。</para>
/// </remarks>
public sealed class SampleQueue
{
    private readonly BoundedFrameBuffer<AudioFrame> _buffer;

    /// <summary>
    /// 初始化 <see cref="SampleQueue"/> 的新实例。
    /// </summary>
    /// <param name="capacity">最大容量（帧数），默认 60（音频帧更小更频繁）。</param>
    /// <param name="maxDuration">最大缓冲时长，默认 3 秒。</param>
    /// <param name="maxBytes">最大缓冲字节数，默认 100MB。</param>
    public SampleQueue(
        int capacity = 60,
        TimeSpan? maxDuration = null,
        long? maxBytes = null)
    {
        _buffer = new BoundedFrameBuffer<AudioFrame>(
            capacity,
            maxDuration ?? TimeSpan.FromSeconds(3),
            maxBytes ?? 100 * 1024 * 1024L,
            static frame => frame.Data.Length,
            static frame => frame.Timestamp);
    }

    /// <summary>当前队列长度。</summary>
    public int Count => _buffer.Count;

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
    public ValueTask EnqueueAsync(AudioFrame frame, CancellationToken ct = default) =>
        _buffer.EnqueueAsync(frame, ct);

    /// <summary>
    /// 尝试入队（非阻塞，满或已完成时返回 false）。
    /// </summary>
    public bool TryEnqueue(AudioFrame frame) => _buffer.TryEnqueue(frame);

    /// <summary>
    /// 异步出队（空时异步等待）。
    /// 所有权从队列转移到消费者。
    /// </summary>
    /// <remarks>队列已完成且无残留帧时抛出 <see cref="System.Threading.Channels.ChannelClosedException"/>。</remarks>
    public ValueTask<AudioFrame> DequeueAsync(CancellationToken ct = default) =>
        _buffer.DequeueAsync(ct);

    /// <summary>
    /// 尝试出队（非阻塞）。
    /// </summary>
    public bool TryDequeue(out AudioFrame? frame) => _buffer.TryDequeue(out frame);

    /// <summary>
    /// 查看队首帧（不移除）。无帧时返回 null。
    /// </summary>
    public AudioFrame? Peek() => _buffer.Peek();

    /// <summary>
    /// 清空队列并 Dispose 所有帧。
    /// </summary>
    /// <param name="pool">帧对象池（可为 null = Dispose 帧而非归还到池）。</param>
    public void Clear(IFramePool<AudioFrame>? pool = null) => _buffer.Clear(pool);

    /// <summary>
    /// 标记队列完成（流结束），解除所有阻塞。
    /// </summary>
    /// <remarks>等待空间的生产者与等待数据的消费者按 ChannelClosedException 语义失败；残留帧仍可出队直到排空。</remarks>
    public void Complete() => _buffer.Complete();

    /// <summary>
    /// 重置队列。将已 Complete 的队列恢复为可写入状态。
    /// 用于 Seek after stream end / 重播（Ended->Playing）场景。
    /// </summary>
    /// <param name="pool">帧对象池（可为 null = Dispose 残留帧而非归还）。</param>
    /// <remarks>
    /// 必须 Pool-aware：残留帧归还到池而非 Dispose，否则重播/多次 Seek 会持续消耗池容量直至饿死。
    /// 残留帧清空、账簿归零与重新开放入队在同一同步边界内完成，等待中的生产者/消费者被唤醒后按新状态继续。
    /// </remarks>
    public void Reset(IFramePool<AudioFrame>? pool = null) => _buffer.Reset(pool);
}
