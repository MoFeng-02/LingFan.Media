using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="FrameQueue"/> 统计账簿的并发不变量：多生产者/多消费者并发记账后，
/// 排空的队列必须恢复可入队（账簿净漂移为零）。
/// </summary>
/// <remarks>
/// <para>失效面是并发记账而非吞吐：入队记账在通道写入成功之后提交，消费者可能先于生产者
/// 完成扣减；账簿若把瞬态负值在写侧抹平，「先扣后加」的时序差会沉淀为永久虚增，
/// 让字节上限提前恒满、空队列永久拒收。这里用「一帧即满」的字节上限放大漂移后果，
/// 以终态行为（排空后能否入队）断言，不复制账簿算法。</para>
/// <para>不调用 Complete：完成会关闭写入端，探针将无法区分拒收原因。生产结束后按消费者数
/// 投入哨兵帧（FIFO 保证真实帧先被排空），消费者见哨兵即退出，无轮询。</para>
/// </remarks>
public sealed class FrameQueueConcurrencyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 哨兵时间戳：真实帧时间戳远小于此值，消费者据此识别终止信号。
    private static readonly TimeSpan SentinelTimestamp = TimeSpan.MaxValue;

    private static VideoFrame NewFrame(TimeSpan timestamp) =>
        new(2, 2, PixelFormat.BGRA32, new SoftwareFrameResource(2, 2, PixelFormat.BGRA32, 16),
            timestamp, TimeSpan.FromMilliseconds(33), true);

    /// <summary>
    /// 并发入队/出队全部完成后，排空的队列必须仍可入队（账簿无永久虚增）。
    /// </summary>
    [Fact]
    public async Task ConcurrentEnqueueDequeue_WhenDrained_StillAcceptsNewFrames()
    {
        const int producerCount = 4;
        const int framesPerProducer = 5000;
        const int consumerCount = 4;

        // 2x2 BGRA32 = 16 字节/帧；上限 16 = 1 帧：任何一次净虚增都会让终态探针被拒。
        // 时长上限放到 1 小时使其不参与判定；容量 2 让通道常满，入队多走异步续体，
        // 「帧已可见、记账未提交」的窗口被调度延迟拉大，并发记账竞态充分暴露。
        var queue = new FrameQueue(capacity: 2, maxDuration: TimeSpan.FromHours(1), maxBytes: 16);

        var producers = Enumerable.Range(0, producerCount).Select(p => Task.Run(async () =>
        {
            for (int i = 0; i < framesPerProducer; i++)
                await queue.EnqueueAsync(NewFrame(TimeSpan.FromMilliseconds(i * 33 + p)), Ct);
        })).ToArray();

        long dequeuedTotal = 0;
        var consumers = Enumerable.Range(0, consumerCount).Select(_ => Task.Run(async () =>
        {
            while (true)
            {
                var frame = await queue.DequeueAsync(Ct);
                if (frame.Timestamp == SentinelTimestamp)
                {
                    frame.Dispose();
                    break;
                }
                Interlocked.Increment(ref dequeuedTotal);
                frame.Dispose();
            }
        })).ToArray();

        await Task.WhenAll(producers);
        // 哨兵在全部真实帧之后入队（FIFO），每个消费者恰好消费一个哨兵后退出。
        for (int i = 0; i < consumerCount; i++)
            await queue.EnqueueAsync(NewFrame(SentinelTimestamp), Ct);
        await Task.WhenAll(consumers);

        // 帧数守恒：通道不丢帧（账簿断言的前提）
        Interlocked.Read(ref dequeuedTotal).Should().Be(producerCount * framesPerProducer);
        queue.Count.Should().Be(0);

        // 终态对账：排空后必须仍可入队。账簿若沉淀了虚增字节，此处会被误判满而拒收。
        var probe = NewFrame(TimeSpan.Zero);
        queue.TryEnqueue(probe).Should().BeTrue();
        queue.TryDequeue(out var returned).Should().BeTrue();
        returned.Should().BeSameAs(probe);
        probe.Dispose();
    }
}
