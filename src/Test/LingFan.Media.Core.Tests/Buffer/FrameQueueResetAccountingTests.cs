using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="FrameQueue"/> 账簿的复位交错与生产背压锚定：
/// Clear/Reset 与入队记账续体交错不得沉淀永久虚增（世代守卫）；
/// 时长/字节上限对异步生产路径（EnqueueAsync）同样生效，而非仅 TryEnqueue 受限。
/// </summary>
/// <remarks>
/// 以终态行为断言（虚增后空队列能否入队、超限后生产是否背压），不复制账簿算法。
/// 字节上限取「一帧即满」放大漂移后果；时长上限放到 1 小时使其不参与字节用例的判定。
/// </remarks>
public sealed class FrameQueueResetAccountingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static VideoFrame NewFrame(TimeSpan timestamp) =>
        new(2, 2, PixelFormat.BGRA32, new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
            timestamp, TimeSpan.FromMilliseconds(33), true);

    /// <summary>
    /// 入队等待期间发生 Clear：迟到落地的旧世代记账须被丢弃，排空后的队列仍可入队。
    /// 失败证明被清掉的帧的记账迟到提交，字节永久虚增使空队列恒满拒收。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ClearDuringPendingWrite_DoesNotInflateStats()
    {
        var queue = new FrameQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        queue.TryEnqueue(NewFrame(TimeSpan.Zero)).Should().BeTrue(); // 16 字节，上限已到

        // B 的入队停在字节上限等待；Clear 排空并归零（世代自增）。
        var pending = queue.EnqueueAsync(NewFrame(TimeSpan.FromMilliseconds(66)), Ct);
        await Task.Delay(50, Ct);
        queue.Clear();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        queue.Count.Should().Be(1, "Clear 后 B 写入成功");
        queue.TryEnqueue(NewFrame(TimeSpan.FromMilliseconds(99))).Should()
            .BeTrue("旧世代记账迟到落地不得虚增统计、令空队列永久拒收");

        while (queue.TryDequeue(out var f)) f!.Dispose();
    }

    /// <summary>
    /// 字节上限已到：异步生产路径须背压等待消费者排空（而非仅容量背压）。
    /// 失败证明 MaxBytes 对 EnqueueAsync 生产链失效（只有 TryEnqueue 受限）。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_ByteLimitReached_BlocksUntilDrained()
    {
        var queue = new FrameQueue(capacity: 8, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);
        await queue.EnqueueAsync(NewFrame(TimeSpan.Zero), Ct); // 16 字节，上限已到

        var pending = queue.EnqueueAsync(NewFrame(TimeSpan.FromMilliseconds(33)), Ct);
        await Task.Delay(200, Ct);
        pending.IsCompleted.Should().BeFalse("字节上限已到，生产路径须背压等待");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained!.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        queue.Count.Should().Be(1);

        while (queue.TryDequeue(out var f)) f!.Dispose();
    }

    /// <summary>
    /// 时长上限已到：异步生产路径须背压等待消费者排空。
    /// </summary>
    [Fact]
    public async Task EnqueueAsync_DurationLimitReached_BlocksUntilDrained()
    {
        var queue = new FrameQueue(capacity: 8, maxDuration: TimeSpan.FromMilliseconds(33), maxBytes: long.MaxValue);
        await queue.EnqueueAsync(NewFrame(TimeSpan.Zero), Ct);
        await queue.EnqueueAsync(NewFrame(TimeSpan.FromMilliseconds(33)), Ct); // span=33ms，上限已到

        var pending = queue.EnqueueAsync(NewFrame(TimeSpan.FromMilliseconds(66)), Ct);
        await Task.Delay(200, Ct);
        pending.IsCompleted.Should().BeFalse("时长上限已到，生产路径须背压等待");

        queue.TryDequeue(out var drained).Should().BeTrue();
        drained!.Dispose();
        await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        while (queue.TryDequeue(out var f)) f!.Dispose();
    }
}
