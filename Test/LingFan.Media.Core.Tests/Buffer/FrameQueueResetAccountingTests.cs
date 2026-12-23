using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="FrameQueue"/> 账簿的复位交错与生产背压锚定：
/// Clear/Reset 与入队/出队交错时，等待中的生产者被唤醒后写入当前队列并如实计入新账簿，
/// 等待中的消费者被唤醒后按新状态继续；时长/字节上限对异步生产路径（EnqueueAsync）同样生效。
/// </summary>
/// <remarks>
/// 以终态行为断言（复位后待写入帧是否可读、是否计入字节上限、取消/关闭后能否继续入队），
/// 不复制账簿算法。字节上限取「一帧即满」放大记账偏差的后果；时长上限放到 1 小时使其不参与字节用例的判定。
/// </remarks>
public sealed class FrameQueueResetAccountingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static VideoFrame NewFrame(TimeSpan timestamp) =>
        new(2, 2, PixelFormat.BGRA32, new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
            timestamp, TimeSpan.FromMilliseconds(33), true);

    /// <summary>
    /// 入队等待期间发生 Clear：等待中的 B 被唤醒并写入当前队列，其字节如实计入新账簿；
    /// 在 B 被排空前，16 字节上限下的下一帧 C 必须被拒绝，排空 B 后才可再入队。
    /// 失败证明 B 入队却未记账，令实际内容突破 MaxBytes 背压上限。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ClearDuringPendingWrite_CountsPendingFrameInFreshLedger()
    {
        var queue = new FrameQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(first).Should().BeTrue(); // 16 字节，上限已到

        var second = NewFrame(TimeSpan.FromMilliseconds(66));
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，入队等待空间");

        queue.Clear();

        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        first.IsDisposed.Should().BeTrue("Clear 释放被清走的帧");
        queue.Count.Should().Be(1, "Clear 后 B 写入成功");
        queue.Peek().Should().BeSameAs(second);

        var third = NewFrame(TimeSpan.FromMilliseconds(99));
        queue.TryEnqueue(third).Should().BeFalse("B 已计入新账簿，字节上限已到，不得再收 C");
        third.IsDisposed.Should().BeFalse("入队被拒时帧所有权留在调用方");

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();

        queue.TryEnqueue(third).Should().BeTrue("排空 B 后字节账簿归零，C 可入队");
        queue.TryDequeue(out var last).Should().BeTrue();
        last.Should().BeSameAs(third);
        third.Dispose();
    }

    /// <summary>
    /// 字节上限已到：异步生产路径须背压等待消费者排空（而非仅容量背压）。
    /// 失败证明 MaxBytes 对 EnqueueAsync 生产链失效（只有 TryEnqueue 受限）。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ByteLimitReached_BlocksUntilDrained()
    {
        var queue = new FrameQueue(capacity: 8, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = NewFrame(TimeSpan.Zero);
        await queue.EnqueueAsync(first, Ct); // 16 字节，上限已到

        var second = NewFrame(TimeSpan.FromMilliseconds(33));
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，生产路径须背压等待");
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
        var queue = new FrameQueue(capacity: 8, maxDuration: TimeSpan.FromMilliseconds(33), maxBytes: long.MaxValue);
        var first = NewFrame(TimeSpan.Zero);
        var second = NewFrame(TimeSpan.FromMilliseconds(33));
        await queue.EnqueueAsync(first, Ct);
        await queue.EnqueueAsync(second, Ct); // 已缓冲跨度 33ms，上限已到

        var third = NewFrame(TimeSpan.FromMilliseconds(66));
        var pending = queue.EnqueueAsync(third, Ct);
        pending.IsCompleted.Should().BeFalse("时长上限已到，生产路径须背压等待");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Count.Should().Be(2);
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
        var queue = new FrameQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(first).Should().BeTrue();

        var second = NewFrame(TimeSpan.FromMilliseconds(20));
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，入队等待空间");

        queue.Reset();

        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        first.IsDisposed.Should().BeTrue("Reset 清走旧帧");
        queue.Count.Should().Be(1);
        queue.Peek().Should().BeSameAs(second, "Reset 后新帧进入当前队列且可被读者读到");

        var third = NewFrame(TimeSpan.FromMilliseconds(40));
        queue.TryEnqueue(third).Should().BeFalse("B 已计入新账簿，字节上限已到");
        third.Dispose();

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();
        queue.Count.Should().Be(0);
    }

    /// <summary>
    /// 容量满导致入队等待期间发生 Reset：等待中的生产者须被唤醒并写入重置后的队列。
    /// 失败证明 Reset 只换队列不唤醒等待容量的生产者。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ResetDuringPendingCapacity_WakesProducerIntoFreshQueue()
    {
        var queue = new FrameQueue(capacity: 1, maxDuration: TimeSpan.FromHours(1), maxBytes: long.MaxValue);
        var first = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(first).Should().BeTrue();

        var second = NewFrame(TimeSpan.FromMilliseconds(20));
        var pending = queue.EnqueueAsync(second, Ct);
        pending.IsCompleted.Should().BeFalse("容量已满，入队等待空间");

        queue.Reset();

        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        first.IsDisposed.Should().BeTrue();
        queue.Count.Should().Be(1);
        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();
    }

    /// <summary>
    /// 等待数据的消费者跨过 Reset：Reset 唤醒后重新等待，随后入队的新帧必须交付给它，
    /// 不得滞留在旧通道里，且出队后字节账簿准确归零。
    /// 失败证明 Reset 后旧读者永远收不到新帧或新帧写入无消费者的旧通道。
    /// </summary>
    [Fact]
    public async Task DequeueAsync_WaitingBeforeReset_ReceivesFrameEnqueuedAfterReset()
    {
        var queue = new FrameQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var pendingRead = queue.DequeueAsync(Ct).AsTask();
        pendingRead.IsCompleted.Should().BeFalse("队列为空，出队等待数据");

        queue.Reset();

        var frame = NewFrame(TimeSpan.FromMilliseconds(30));
        queue.TryEnqueue(frame).Should().BeTrue();
        var read = await pendingRead.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        read.Should().BeSameAs(frame, "Reset 后入队的新帧须由等待中的消费者读到");
        queue.Count.Should().Be(0);
        frame.Dispose();

        var next = NewFrame(TimeSpan.FromMilliseconds(60));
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
        var queue = new FrameQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var pendingRead = queue.DequeueAsync(Ct).AsTask();
        pendingRead.IsCompleted.Should().BeFalse();

        queue.Clear();

        var frame = NewFrame(TimeSpan.FromMilliseconds(30));
        queue.TryEnqueue(frame).Should().BeTrue();
        var read = await pendingRead.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        read.Should().BeSameAs(frame);
        queue.Count.Should().Be(0);
        frame.Dispose();
    }

    /// <summary>
    /// 等待空间的生产者遇到 Complete：按 ChannelClosedException 失败，帧所有权留在调用方且不记账；
    /// 已入队残留帧仍可出队，排空后 IsCompleted 为 true 且新入队被拒。
    /// </summary>
    [Fact]
    public async Task Complete_WakesWaitingProducerWithChannelClosedException()
    {
        var queue = new FrameQueue(capacity: 1, maxDuration: TimeSpan.FromHours(1), maxBytes: long.MaxValue);
        var first = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(first).Should().BeTrue();

        var blocked = NewFrame(TimeSpan.FromMilliseconds(20));
        var pending = queue.EnqueueAsync(blocked, Ct);
        pending.IsCompleted.Should().BeFalse("容量已满，入队等待空间");

        queue.Complete();

        Func<Task> act = async () => await pending;
        await act.Should().ThrowAsync<ChannelClosedException>();
        blocked.IsDisposed.Should().BeFalse("入队失败时帧所有权留在调用方");
        queue.Count.Should().Be(1, "被拒绝的帧不得入队或记账");
        queue.IsCompleted.Should().BeFalse("残留帧排空前不算完成");

        queue.TryEnqueue(blocked).Should().BeFalse("已完成队列拒绝同步入队");
        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();
        queue.IsCompleted.Should().BeTrue("生产者已完成且残留帧已排空");

        Func<Task> read = async () => await queue.DequeueAsync(Ct);
        await read.Should().ThrowAsync<ChannelClosedException>();
        blocked.Dispose();
    }

    /// <summary>
    /// 等待数据的消费者遇到 Complete：按 ChannelClosedException 失败；IsCompleted 为 true。
    /// </summary>
    [Fact]
    public async Task Complete_WakesWaitingConsumerWithChannelClosedException()
    {
        var queue = new FrameQueue();
        var pending = queue.DequeueAsync(Ct).AsTask();
        pending.IsCompleted.Should().BeFalse();

        queue.Complete();

        Func<Task> act = async () => await pending;
        await act.Should().ThrowAsync<ChannelClosedException>();
        queue.IsCompleted.Should().BeTrue();
        queue.TryEnqueue(NewFrame(TimeSpan.Zero)).Should().BeFalse("已完成队列拒绝新帧");
    }

    /// <summary>
    /// Complete 后 TryEnqueue 返回 false 且不记账、不释放调用方帧；Reset 清走残留帧并重新开放入队。
    /// </summary>
    [Fact]
    public async Task Reset_ReopensCompletedQueue_AndTryEnqueueAfterCompleteReturnsFalse()
    {
        var queue = new FrameQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(first).Should().BeTrue();
        queue.Complete();
        queue.IsCompleted.Should().BeFalse("残留帧未排空");

        var second = NewFrame(TimeSpan.FromMilliseconds(20));
        queue.TryEnqueue(second).Should().BeFalse("已完成队列拒绝同步入队");
        second.IsDisposed.Should().BeFalse("拒绝入队不接管所有权");
        queue.Count.Should().Be(1);

        queue.Reset();
        first.IsDisposed.Should().BeTrue("Reset 清走残留帧");
        queue.IsCompleted.Should().BeFalse("Reset 后重新开放");
        queue.Count.Should().Be(0);

        queue.TryEnqueue(second).Should().BeTrue("Reset 后可继续入队");
        var third = NewFrame(TimeSpan.FromMilliseconds(40));
        queue.TryEnqueue(third).Should().BeFalse("第二帧已如实计入 16 字节上限");

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(second);
        second.Dispose();
        await queue.EnqueueAsync(third, Ct);
        queue.Clear();
    }

    /// <summary>
    /// Complete 后 Clear 排空残留帧：IsCompleted 变为 true，且 Clear 不重新开放入队。
    /// </summary>
    [Fact]
    public async Task Clear_AfterComplete_KeepsCompletedState()
    {
        var queue = new FrameQueue();
        var frame = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(frame).Should().BeTrue();
        queue.Complete();

        queue.Clear();

        frame.IsDisposed.Should().BeTrue();
        queue.Count.Should().Be(0);
        queue.IsCompleted.Should().BeTrue("Clear 排空残留帧后保持完成状态");
        queue.TryEnqueue(NewFrame(TimeSpan.Zero)).Should().BeFalse("Clear 不重新开放入队");
        Func<Task> read = async () => await queue.DequeueAsync(Ct);
        await read.Should().ThrowAsync<ChannelClosedException>();
    }

    /// <summary>
    /// 旧读者在 Reset 前取走的帧不影响新账簿：其迟到释放或字段变化不得从新一代字节统计中重复扣减。
    /// </summary>
    [Fact]
    public void Reset_AfterOldReaderDequeued_DoesNotPolluteFreshLedger()
    {
        var queue = new FrameQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var oldFrame = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(oldFrame).Should().BeTrue();
        queue.TryDequeue(out var taken).Should().BeTrue();
        taken.Should().BeSameAs(oldFrame);

        queue.Reset();
        oldFrame.Dispose(); // 旧读者在 Reset 后才释放旧帧

        var fresh = NewFrame(TimeSpan.FromMilliseconds(50));
        queue.TryEnqueue(fresh).Should().BeTrue();
        var probe = NewFrame(TimeSpan.FromMilliseconds(70));
        queue.TryEnqueue(probe).Should().BeFalse("新账簿只计新帧的 16 字节，不得被旧帧重复扣减");

        queue.TryDequeue(out var dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(fresh);
        fresh.Dispose();
        queue.TryEnqueue(probe).Should().BeTrue("排空新帧后账簿归零");
        probe.Dispose();
        queue.Clear();
    }

    /// <summary>
    /// 等待空间期间取消：抛出取消异常且不入队、不记账，帧所有权留在调用方；排空后仍可接收满上限帧。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_CancelWhileWaiting_DoesNotEnqueueOrAccount()
    {
        var queue = new FrameQueue(capacity: 4, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        var first = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(first).Should().BeTrue();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = NewFrame(TimeSpan.FromMilliseconds(20));
        var pending = queue.EnqueueAsync(cancelled, cts.Token);
        pending.IsCompleted.Should().BeFalse("字节上限已到，入队等待空间");

        cts.Cancel();
        Func<Task> act = async () => await pending;
        await act.Should().ThrowAsync<OperationCanceledException>();
        cancelled.IsDisposed.Should().BeFalse("取消的入队不接管所有权");
        queue.Count.Should().Be(1);

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained.Should().BeSameAs(first);
        first.Dispose();
        queue.TryEnqueue(cancelled).Should().BeTrue("取消的入队不得虚增字节使空队列误判满");
        cancelled.Dispose();
        queue.Clear();
    }
}
