using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="SampleQueue"/> 账簿的写前快照、世代守卫与读取侧钳位：
/// 取消/关闭/清空交错不得沉淀虚增，异步生产路径同样受时长/字节上限背压，
/// 消费者先于生产者扣减的瞬态负值不得被写侧抹平为永久虚增。
/// </summary>
/// <remarks>
/// 以终态行为断言（取消/清空后空队列或未满队列能否继续入队），不复制账簿算法。
/// 字节上限取「一帧即满」放大漂移后果；时长上限放到 1 小时使其不参与字节用例的判定。
/// </remarks>
public sealed class SampleQueueResetAccountingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AudioFrame Frame(int bytes, int timestampMs = 0) =>
        new(new byte[bytes], 48000, 2, SampleFormat.S16,
            TimeSpan.FromMilliseconds(timestampMs), TimeSpan.FromMilliseconds(20), bytes / 4);

    /// <summary>
    /// 字节上限已到：异步生产路径须背压等待（与 TryEnqueue 的 IsFull 同口径）。
    /// 失败证明 MaxBytes 只约束 TryEnqueue，EnqueueAsync 可无限突破缓冲上限。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ByteLimitReached_BlocksUntilDrained()
    {
        var queue = new SampleQueue(capacity: 8, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        await queue.EnqueueAsync(Frame(16), Ct);

        var pending = queue.EnqueueAsync(Frame(16, 20), Ct);
        await Task.Delay(200, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，异步生产路径须背压等待");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained!.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Count.Should().Be(1);
        queue.Clear();
    }

    /// <summary>
    /// 时长上限已到：异步生产路径须背压等待消费者排空。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_DurationLimitReached_BlocksUntilDrained()
    {
        var queue = new SampleQueue(capacity: 8, maxDuration: TimeSpan.FromMilliseconds(33), maxBytes: long.MaxValue);
        await queue.EnqueueAsync(Frame(16, 0), Ct);
        await queue.EnqueueAsync(Frame(16, 33), Ct); // 已缓冲跨度 33ms，上限已到

        var pending = queue.EnqueueAsync(Frame(16, 66), Ct);
        await Task.Delay(200, Ct);
        pending.IsCompleted.Should().BeFalse("时长上限已到，异步生产路径须背压等待");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained!.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Clear();
    }

    /// <summary>
    /// 入队等待期间被取消：不得留下虚增字节，取走唯一入队帧后空队列仍可接收满上限的一帧。
    /// 失败证明取消的入队提前记账，令空队列被误判满而永久拒收。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_CancelWhileWaiting_DoesNotInflateStats()
    {
        var queue = new SampleQueue(capacity: 8, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        await queue.EnqueueAsync(Frame(16), Ct); // 16 字节，上限已到

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var pending = queue.EnqueueAsync(Frame(16, 20), cts.Token);
        await Task.Delay(100, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，异步生产路径须背压等待");
        cts.Cancel();

        var act = async () => await pending;
        await act.Should().ThrowAsync<OperationCanceledException>();

        queue.TryDequeue(out var first).Should().BeTrue();
        first!.Dispose();
        queue.Count.Should().Be(0);
        queue.TryEnqueue(Frame(16, 40)).Should().BeTrue("被取消的入队不得虚增字节使空队列被误判满");
        queue.Clear();
    }

    /// <summary>
    /// 入队等待期间发生 Clear：迟到落地的旧世代记账须被丢弃，Clear 后写入的帧仍按真实字节计量。
    /// 失败证明被清掉的帧的记账迟到提交，字节永久虚增使未满队列提前拒收。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ClearDuringPendingWrite_DoesNotInflateStats()
    {
        var queue = new SampleQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        queue.TryEnqueue(Frame(16)).Should().BeTrue(); // 16 字节，上限已到

        // B 的入队停在字节上限等待；Clear 排空并归零（世代自增）。
        var pending = queue.EnqueueAsync(Frame(16, 20), Ct);
        await Task.Delay(100, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，异步生产路径须背压等待");
        queue.Clear();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        queue.Count.Should().Be(1, "Clear 后 B 写入成功");
        queue.TryEnqueue(Frame(16, 40)).Should().BeTrue("旧世代记账迟到落地不得虚增统计、令未满队列提前拒收");
        queue.Clear();
    }

    /// <summary>
    /// 消费者在通道写入完成与生产者提交记账之间取走该帧：瞬态负值不得在写侧被抹平，
    /// 否则随后落地的记账变成永久虚增，空队列只能再收一帧。
    /// </summary>
    [Fact]
    public async Task DequeueBeforeProducerCommit_DoesNotPermanentlyInflateStats()
    {
        // 容量 2 被两帧 4 字节填满，让 8 字节的第三个入队挂在 WriteAsync 上（字节 8/16 尚未触顶）；
        // 排队的同步上下文把生产者续体钉到消费者三次出队之后。
        var queue = new SampleQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        queue.TryEnqueue(Frame(4, 0)).Should().BeTrue();
        queue.TryEnqueue(Frame(4, 10)).Should().BeTrue();

        var context = new QueuedSynchronizationContext();
        var previous = SynchronizationContext.Current;
        ValueTask pending;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            pending = queue.EnqueueAsync(Frame(8, 20), Ct);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        pending.IsCompleted.Should().BeFalse("容量已满，写入等待通道腾位");
        queue.TryDequeue(out var first).Should().BeTrue();
        first!.Dispose();
        queue.TryDequeue(out var second).Should().BeTrue();
        second!.Dispose();
        queue.TryDequeue(out var third).Should().BeTrue("腾位后第三个入队已写入通道，但记账续体尚未执行");
        third!.Dispose();

        context.RunAll(); // 生产者续体此刻才提交记账
        pending.IsCompleted.Should().BeTrue();

        // 队列已空：账簿若被写侧钳位污染会残留 8 字节，两帧 8 字节中的第二帧将被误拒。
        queue.TryEnqueue(Frame(8, 40)).Should().BeTrue();
        queue.TryEnqueue(Frame(8, 60)).Should().BeTrue("两帧合计 16 字节，恰好等于上限；虚增会使第二帧被误拒");
        queue.Clear();
    }

    /// <summary>把投递的续体排队、由测试显式执行的同步上下文。</summary>
    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_queue)
                _queue.Enqueue((d, state));
        }

        public void RunAll()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) work;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                        return;
                    work = _queue.Dequeue();
                }

                work.Callback(work.State);
            }
        }
    }
}
