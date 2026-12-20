using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="FrameQueue"/> 的所有权与三重限制语义：容量、时长、字节。
/// </summary>
/// <remarks>
/// <para>队列的契约核心是「入队即转移所有权、Clear/Reset 必须归还帧」——
/// 漏归还会让帧池容量被耗尽，后续解码取不到帧。用例因此重点断言帧的释放状态。</para>
/// <para>不测并发吞吐：并发时序只在真实解码/渲染线程组合下才有意义，归探针。</para>
/// </remarks>
public sealed class FrameQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static VideoFrame Frame(int width, int height, PixelFormat format, double timestampSeconds) =>
        new(width, height, format, new SoftwareFrameResource(width, height, format, 16),
            TimeSpan.FromSeconds(timestampSeconds), TimeSpan.FromMilliseconds(33), true);

    /// <summary>默认容量为 8 帧（headless 优先）。</summary>
    [Fact]
    public void Defaults_MatchDocumentedHeadlessPolicy()
    {
        var queue = new FrameQueue();

        queue.Capacity.Should().Be(8);
        queue.MaxDuration.Should().Be(TimeSpan.FromSeconds(2));
        queue.MaxBytes.Should().Be(96L * 1024 * 1024);
        queue.Count.Should().Be(0);
    }

    /// <summary>入队后计数增加，出队后计数减少。</summary>
    [Fact]
    public async Task EnqueueAndDequeue_UpdatesCount()
    {
        var queue = new FrameQueue();
        VideoFrame frame = Frame(2, 2, PixelFormat.YUV420P, 0);

        await queue.EnqueueAsync(frame, Ct);
        queue.Count.Should().Be(1);

        VideoFrame dequeued = await queue.DequeueAsync(Ct);
        dequeued.Should().BeSameAs(frame);
        queue.Count.Should().Be(0);
    }

    /// <summary>先进先出：出队顺序与入队顺序一致。</summary>
    [Fact]
    public async Task Dequeue_PreservesFifoOrder()
    {
        var queue = new FrameQueue();
        VideoFrame first = Frame(2, 2, PixelFormat.YUV420P, 0);
        VideoFrame second = Frame(2, 2, PixelFormat.YUV420P, 1);

        await queue.EnqueueAsync(first, Ct);
        await queue.EnqueueAsync(second, Ct);

        (await queue.DequeueAsync(Ct)).Should().BeSameAs(first);
        (await queue.DequeueAsync(Ct)).Should().BeSameAs(second);
    }

    /// <summary>容量满后 TryEnqueue 应返回 false 且不接收该帧。</summary>
    [Fact]
    public void TryEnqueue_WhenCapacityReached_ReturnsFalse()
    {
        var queue = new FrameQueue(capacity: 2);
        VideoFrame third = Frame(2, 2, PixelFormat.YUV420P, 2);

        queue.TryEnqueue(Frame(2, 2, PixelFormat.YUV420P, 0)).Should().BeTrue();
        queue.TryEnqueue(Frame(2, 2, PixelFormat.YUV420P, 1)).Should().BeTrue();
        queue.TryEnqueue(third).Should().BeFalse();

        queue.Count.Should().Be(2);
        third.IsDisposed.Should().BeFalse();
    }

    /// <summary>
    /// 缓冲跨度达到 <see cref="FrameQueue.MaxDuration"/> 后拒绝继续入队（三重限制之一）。
    /// </summary>
    /// <remarks>
    /// 判定依据是「已缓冲帧的跨度」而非「加入新帧后的跨度」：跨度由首帧与末帧时间戳之差得出，
    /// 因此上限恰好在下一帧被拒时生效，缓冲实际跨度可以等于上限但不会超过它。
    /// </remarks>
    [Fact]
    public void TryEnqueue_WhenBufferedSpanReachesDurationLimit_ReturnsFalse()
    {
        var queue = new FrameQueue(capacity: 16, maxDuration: TimeSpan.FromSeconds(1));

        queue.TryEnqueue(Frame(2, 2, PixelFormat.YUV420P, 0)).Should().BeTrue();
        queue.TryEnqueue(Frame(2, 2, PixelFormat.YUV420P, 1.0)).Should().BeTrue();
        queue.TryEnqueue(Frame(2, 2, PixelFormat.YUV420P, 2.0)).Should().BeFalse();

        queue.Count.Should().Be(2);
    }

    /// <summary>字节数达到上限后应拒绝继续入队（按真实像素格式计费）。</summary>
    [Fact]
    public void TryEnqueue_WhenByteLimitReached_ReturnsFalse()
    {
        // 2x2 BGRA32 = 16 字节/帧
        var queue = new FrameQueue(capacity: 16, maxDuration: TimeSpan.FromHours(1), maxBytes: 32);

        queue.TryEnqueue(Frame(2, 2, PixelFormat.BGRA32, 0)).Should().BeTrue();
        queue.TryEnqueue(Frame(2, 2, PixelFormat.BGRA32, 0)).Should().BeTrue();
        queue.TryEnqueue(Frame(2, 2, PixelFormat.BGRA32, 0)).Should().BeFalse();
    }

    /// <summary>字节计费按像素格式区分：YUV420P 是 BGRA32 的 3/8。</summary>
    /// <remarks>
    /// 字节上限与时长上限同为「已缓冲量达到上限即拒收」语义，判定发生在入队之前，
    /// 因此单帧自身超过上限时仍会被收下，峰值可超出上限一帧。这里如实锁定该行为：
    /// 上限是防止持续堆积的安全网，不是单帧准入的硬门槛。
    /// </remarks>
    [Fact]
    public void ByteAccounting_DiffersByPixelFormat()
    {
        // 4x4 YUV420P = 24 字节；上限 24，第二帧到达时已满
        var yuvQueue = new FrameQueue(capacity: 16, maxDuration: TimeSpan.FromHours(1), maxBytes: 24);
        yuvQueue.TryEnqueue(Frame(4, 4, PixelFormat.YUV420P, 0)).Should().BeTrue();
        yuvQueue.TryEnqueue(Frame(4, 4, PixelFormat.YUV420P, 0)).Should().BeFalse();

        // 同样 4x4 但 BGRA32 = 64 字节：首帧放行（入队前账簿为空），随后立即满
        var bgraQueue = new FrameQueue(capacity: 16, maxDuration: TimeSpan.FromHours(1), maxBytes: 24);
        bgraQueue.TryEnqueue(Frame(4, 4, PixelFormat.BGRA32, 0)).Should().BeTrue();
        bgraQueue.TryEnqueue(Frame(4, 4, PixelFormat.BGRA32, 0)).Should().BeFalse();
    }

    /// <summary>Clear 应释放所有残留帧，防止 GPU 资源泄漏。</summary>
    [Fact]
    public async Task Clear_DisposesAllFrames()
    {
        var queue = new FrameQueue();
        VideoFrame a = Frame(2, 2, PixelFormat.YUV420P, 0);
        VideoFrame b = Frame(2, 2, PixelFormat.YUV420P, 1);
        await queue.EnqueueAsync(a, Ct);
        await queue.EnqueueAsync(b, Ct);

        queue.Clear();

        queue.Count.Should().Be(0);
        a.IsDisposed.Should().BeTrue();
        b.IsDisposed.Should().BeTrue();
    }

    /// <summary>完成标记在残留帧排空后才生效（消费者据此判断收尾时机）。</summary>
    [Fact]
    public async Task Complete_TakesEffectAfterRemainingFramesAreDrained()
    {
        var queue = new FrameQueue();
        await queue.EnqueueAsync(Frame(2, 2, PixelFormat.YUV420P, 0), Ct);

        queue.Complete();
        queue.IsCompleted.Should().BeFalse();

        await queue.DequeueAsync(Ct);
        queue.IsCompleted.Should().BeTrue();
    }

    /// <summary>Reset 应释放残留帧并把已完成的队列恢复为可写入。</summary>
    [Fact]
    public async Task Reset_ReopensCompletedQueue()
    {
        var queue = new FrameQueue();
        VideoFrame leftover = Frame(2, 2, PixelFormat.YUV420P, 0);
        await queue.EnqueueAsync(leftover, Ct);
        queue.Complete();

        queue.Reset();

        leftover.IsDisposed.Should().BeTrue();
        queue.Count.Should().Be(0);
        queue.IsCompleted.Should().BeFalse();

        await queue.EnqueueAsync(Frame(2, 2, PixelFormat.YUV420P, 1), Ct);
        queue.Count.Should().Be(1);
    }

    /// <summary>Peek 不改变队列长度。</summary>
    [Fact]
    public async Task Peek_DoesNotRemoveFrame()
    {
        var queue = new FrameQueue();
        VideoFrame frame = Frame(2, 2, PixelFormat.YUV420P, 0);
        await queue.EnqueueAsync(frame, Ct);

        queue.Peek().Should().BeSameAs(frame);
        queue.Count.Should().Be(1);
    }

    /// <summary>空队列 Peek 返回 null。</summary>
    [Fact]
    public void Peek_OnEmptyQueue_ReturnsNull()
    {
        new FrameQueue().Peek().Should().BeNull();
    }

    /// <summary>空队列 TryDequeue 返回 false 且输出为 null。</summary>
    [Fact]
    public void TryDequeue_OnEmptyQueue_ReturnsFalse()
    {
        new FrameQueue().TryDequeue(out VideoFrame? frame).Should().BeFalse();
        frame.Should().BeNull();
    }

    /// <summary>取消的入队不得虚增字节账簿（否则后续入队被误判满而永久拒收）。</summary>
    /// <remarks>
    /// 计费必须在写入成功后才提交：写入因取消抛出时帧未入队，账簿若已自增就会单调漂移，
    /// 让 IsFull 持续误判。这里用「恰好一帧即满」的字节上限放大漂移后果。
    /// </remarks>
    [Fact]
    public async Task EnqueueAsync_WhenCancelled_DoesNotDriftByteAccounting()
    {
        // 4x4 YUV420P = 24 字节；上限 24，正常一帧即满
        var queue = new FrameQueue(capacity: 16, maxDuration: TimeSpan.FromHours(1), maxBytes: 24);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = async () => await queue.EnqueueAsync(Frame(4, 4, PixelFormat.YUV420P, 0), cts.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();

        // 账簿未漂移：下一帧仍应被收下（若已虚增 24 字节则此处会被误判满而拒收）
        queue.TryEnqueue(Frame(4, 4, PixelFormat.YUV420P, 0)).Should().BeTrue();
    }
}
