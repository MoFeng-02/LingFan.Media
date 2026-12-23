using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="SampleQueue"/> 的复位交错、背压与取消记账锚定：
/// Clear/Reset 与入队/出队交错时，等待中的生产者被唤醒后写入当前队列并如实计入新账簿，
/// 等待中的消费者按新状态继续；异步生产路径同样受时长/字节上限背压，取消不留下虚增字节。
/// </summary>
/// <remarks>
/// 以终态行为断言（复位后待写入帧是否可读、是否计入字节上限、取消/关闭后能否继续入队），
/// 不复制账簿算法。字节上限取「一帧即满」放大记账偏差的后果；时长上限放到 1 小时使其不参与字节用例的判定。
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
        var first = Frame(16);
        await queue.EnqueueAsync(first, Ct);

        var second = Frame(16, 20);
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，异步生产路径须背压等待");
        queue.Count.Should().Be(1);

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Count.Should().Be(1);
        queue.Peek().Should().BeSameAs(second);
        queue.Clear();
    }

    /// <summary>
    /// 时长上限已到：异步生产路径须背压等待消费者排空。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_DurationLimitReached_BlocksUntilDrained()
    {
        var queue = new SampleQueue(capacity: 8, maxDuration: TimeSpan.FromMilliseconds(33), maxBytes: long.MaxValue);
        var first = Frame(16, 0);
        var second = Frame(16, 33);
        await queue.EnqueueAsync(first, Ct);
        await queue.EnqueueAsync(second, Ct); // 已缓冲跨度 33ms，上限已到

        var third = Frame(16, 66);
        var pending = queue.EnqueueAsync(third, Ct);
        pending.IsCompleted.Should().BeFalse("时长上限已到，异步生产路径须背压等待");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Count.Should().Be(2);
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
        var first = Frame(16);
        await queue.EnqueueAsync(first, Ct); // 16 字节，上限已到

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = Frame(16, 20);
        var pending = queue.EnqueueAsync(cancelled, cts.Token);
        pending.IsCompleted.Should().BeFalse("字节上限已到，异步生产路径须背压等待");
        cts.Cancel();

        Func<Task> act = async () => await pending;
        await act.Should().ThrowAsync<OperationCanceledException>();
        cancelled.IsDisposed.Should().BeFalse("取消的入队不接管所有权");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();
        queue.Count.Should().Be(0);
        queue.TryEnqueue(cancelled).Should().BeTrue("被取消的入队不得虚增字节使空队列被误判满");
        cancelled.Dispose();
        queue.Clear();
    }

    /// <summary>
    /// 入队等待空间期间发生 Clear：等待中的 B 被唤醒并写入当前队列，其字节如实计入新账簿；
    /// 在 B 被排空前，16 字节上限下的下一帧 C 必须被拒绝，排空 B 后才可再入队。
    /// 失败证明 B 入队却未记账，令实际内容突破 MaxBytes 背压上限。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ClearDuringPendingWrite_CountsPendingFrameInFreshLedger()
    {
        var queue = new SampleQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = Frame(16);
        queue.TryEnqueue(first).Should().BeTrue(); // 16 字节，上限已到

        var second = Frame(16, 20);
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，异步生产路径须背压等待");

        queue.Clear();

        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        first.IsDisposed.Should().BeTrue("Clear 释放被清走的帧");
        queue.Count.Should().Be(1, "Clear 后 B 写入成功");
        queue.Peek().Should().BeSameAs(second);

        var third = Frame(16, 40);
        queue.TryEnqueue(third).Should().BeFalse("B 已计入新账簿，字节上限已到，不得再收 C");
        third.IsDisposed.Should().BeFalse("入队被拒时帧所有权留在调用方");

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();
        queue.TryEnqueue(third).Should().BeTrue("排空 B 后字节账簿归零，C 可入队");
        third.Dispose();
        queue.Clear();
    }

    /// <summary>
    /// 队列已满时异步生产者等待空间；消费者取走队首腾位后生产者入队并原子记账，
    /// 全部帧按序排空后空队列可再收满 16 字节（两帧各 8 字节），账簿无漂移。
    /// </summary>
    [Fact]
    public async Task DequeueWhilePendingProducerEnqueues_LeavesLedgerExact()
    {
        var queue = new SampleQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = Frame(4, 0);
        var second = Frame(4, 10);
        queue.TryEnqueue(first).Should().BeTrue();
        queue.TryEnqueue(second).Should().BeTrue();

        var third = Frame(8, 20);
        var pending = queue.EnqueueAsync(third, Ct);
        pending.IsCompleted.Should().BeFalse("容量已满，入队等待空间");

        queue.TryDequeue(out var dequeuedFirst).Should().BeTrue();
        dequeuedFirst.Should().BeSameAs(first);
        first.Dispose();

        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Count.Should().Be(2);

        queue.TryDequeue(out var dequeuedSecond).Should().BeTrue();
        dequeuedSecond.Should().BeSameAs(second);
        second.Dispose();
        queue.TryDequeue(out var dequeuedThird).Should().BeTrue();
        dequeuedThird.Should().BeSameAs(third);
        third.Dispose();

        var fourth = Frame(8, 40);
        var fifth = Frame(8, 60);
        queue.TryEnqueue(fourth).Should().BeTrue();
        queue.TryEnqueue(fifth).Should().BeTrue("两帧合计 16 字节，恰好等于上限；账簿虚增会使第二帧被误拒");
        queue.TryEnqueue(Frame(4, 80)).Should().BeFalse("字节上限已到");
        queue.Clear();
    }

    /// <summary>
    /// 入队等待空间期间发生 Reset：等待中的 B 被唤醒并写入重置后的当前队列，
    /// 新读者可读到 B，其字节如实计入新账簿；排空前 16 字节上限拒绝下一帧。
    /// 失败证明 Reset 更换队列后等待中的生产者写入已废弃队列或入队不记账。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ResetDuringPendingWrite_EntersFreshQueueAndCountsBytes()
    {
        var queue = new SampleQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = Frame(16);
        queue.TryEnqueue(first).Should().BeTrue();

        var second = Frame(16, 20);
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，入队等待空间");

        queue.Reset();

        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        first.IsDisposed.Should().BeTrue("Reset 清走旧帧");
        queue.Count.Should().Be(1);
        queue.Peek().Should().BeSameAs(second, "Reset 后新帧进入当前队列且可被读者读到");

        var third = Frame(16, 40);
        queue.TryEnqueue(third).Should().BeFalse("B 已计入新账簿，字节上限已到");
        third.Dispose();

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();
        queue.Count.Should().Be(0);
    }

    /// <summary>
    /// 等待数据的消费者跨过 Reset：Reset 唤醒后重新等待，随后入队的新帧必须交付给它，
    /// 不得滞留在旧通道里，且出队后字节账簿准确归零。
    /// 失败证明 Reset 后旧读者永远收不到新帧或新帧写入无消费者的旧通道。
    /// </summary>
    [Fact]
    public async Task DequeueAsync_WaitingBeforeReset_ReceivesFrameEnqueuedAfterReset()
    {
        var queue = new SampleQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var pendingRead = queue.DequeueAsync(Ct).AsTask();
        pendingRead.IsCompleted.Should().BeFalse("队列为空，出队等待数据");

        queue.Reset();

        var frame = Frame(16, 30);
        queue.TryEnqueue(frame).Should().BeTrue();
        var read = await pendingRead.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        read.Should().BeSameAs(frame, "Reset 后入队的新帧须由等待中的消费者读到");
        queue.Count.Should().Be(0);
        frame.Dispose();

        var next = Frame(16, 60);
        queue.TryEnqueue(next).Should().BeTrue("读走唯一一帧后字节账簿归零");
        next.Dispose();
        queue.Clear();
    }

    /// <summary>
    /// 等待数据的消费者跨过 Clear：Clear 唤醒后重新等待，随后入队的新帧仍能交付。
    /// </summary>
    [Fact]
    public async Task DequeueAsync_WaitingBeforeClear_ReceivesFrameEnqueuedAfterClear()
    {
        var queue = new SampleQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var pendingRead = queue.DequeueAsync(Ct).AsTask();
        pendingRead.IsCompleted.Should().BeFalse();

        queue.Clear();

        var frame = Frame(16, 30);
        queue.TryEnqueue(frame).Should().BeTrue();
        var read = await pendingRead.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        read.Should().BeSameAs(frame);
        queue.Count.Should().Be(0);
        frame.Dispose();
    }

    /// <summary>
    /// 等待空间的生产者遇到 Complete：按 ChannelClosedException 失败，帧所有权留在调用方且不记账；
    /// 已入队残留帧仍可出队，排空后异步出队抛 ChannelClosedException。
    /// </summary>
    [Fact]
    public async Task Complete_WakesWaitingProducerWithChannelClosedException()
    {
        var queue = new SampleQueue(capacity: 1, maxDuration: TimeSpan.FromHours(1), maxBytes: long.MaxValue);
        var first = Frame(4);
        queue.TryEnqueue(first).Should().BeTrue();

        var blocked = Frame(4, 20);
        var pending = queue.EnqueueAsync(blocked, Ct);
        pending.IsCompleted.Should().BeFalse("容量已满，入队等待空间");

        queue.Complete();

        Func<Task> act = async () => await pending;
        await act.Should().ThrowAsync<ChannelClosedException>();
        blocked.IsDisposed.Should().BeFalse("入队失败时帧所有权留在调用方");
        queue.Count.Should().Be(1, "被拒绝的帧不得入队或记账");

        queue.TryEnqueue(blocked).Should().BeFalse("已完成队列拒绝同步入队");
        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();

        Func<Task> read = async () => await queue.DequeueAsync(Ct);
        await read.Should().ThrowAsync<ChannelClosedException>();
        blocked.Dispose();
    }

    /// <summary>
    /// 等待数据的消费者遇到 Complete：按 ChannelClosedException 失败；新入队被拒。
    /// </summary>
    [Fact]
    public async Task Complete_WakesWaitingConsumerWithChannelClosedException()
    {
        var queue = new SampleQueue();
        var pending = queue.DequeueAsync(Ct).AsTask();
        pending.IsCompleted.Should().BeFalse();

        queue.Complete();

        Func<Task> act = async () => await pending;
        await act.Should().ThrowAsync<ChannelClosedException>();
        queue.TryEnqueue(Frame(4)).Should().BeFalse("已完成队列拒绝新帧");
    }

    /// <summary>
    /// Complete 后 TryEnqueue 返回 false 且不记账、不释放调用方帧；Reset 清走残留帧并重新开放入队。
    /// </summary>
    [Fact]
    public void Reset_ReopensCompletedQueue_AndTryEnqueueAfterCompleteReturnsFalse()
    {
        var queue = new SampleQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = Frame(16);
        queue.TryEnqueue(first).Should().BeTrue();
        queue.Complete();

        var second = Frame(16, 20);
        queue.TryEnqueue(second).Should().BeFalse("已完成队列拒绝同步入队");
        second.IsDisposed.Should().BeFalse("拒绝入队不接管所有权");
        queue.Count.Should().Be(1);

        queue.Reset();
        first.IsDisposed.Should().BeTrue("Reset 清走残留帧");
        queue.Count.Should().Be(0);

        queue.TryEnqueue(second).Should().BeTrue("Reset 后可继续入队");
        var third = Frame(16, 40);
        queue.TryEnqueue(third).Should().BeFalse("第二帧已如实计入 16 字节上限");

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();
        queue.TryEnqueue(third).Should().BeTrue();
        queue.Clear();
    }

    /// <summary>
    /// 旧读者在 Reset 前取走的帧不影响新账簿：其迟到释放或字段变化不得从新一代字节统计中重复扣减。
    /// </summary>
    [Fact]
    public void Reset_AfterOldReaderDequeued_DoesNotPolluteFreshLedger()
    {
        var queue = new SampleQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var oldFrame = Frame(16);
        queue.TryEnqueue(oldFrame).Should().BeTrue();
        queue.TryDequeue(out var taken).Should().BeTrue();
        taken.Should().BeSameAs(oldFrame);

        queue.Reset();
        oldFrame.Dispose(); // 旧读者在 Reset 后才释放旧帧

        var fresh = Frame(16, 50);
        queue.TryEnqueue(fresh).Should().BeTrue();
        var probe = Frame(16, 70);
        queue.TryEnqueue(probe).Should().BeFalse("新账簿只计新帧的 16 字节，不得被旧帧重复扣减");

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(fresh);
        fresh.Dispose();
        queue.TryEnqueue(probe).Should().BeTrue("排空新帧后账簿归零");
        probe.Dispose();
        queue.Clear();
    }
}
