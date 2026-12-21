using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="SampleQueue"/> 的三重容量判据（帧数 / 时长 / 字节）、统计账本随进出队更新、
/// 以及 Complete/Reset 的生命周期语义。
/// </summary>
/// <remarks>
/// 音频队列不允许丢帧，因此「满」必须可预测且严格：判早了浪费缓冲，判晚了阻塞解码线程。
/// 用例对三条判据分别取边界值，并断言队列计数与统计账本同步，而不只看 TryEnqueue 的返回值。
/// 并发入队出队的时序归探针，这里只测单线程确定性语义。
/// </remarks>
public sealed class SampleQueueTests
{
    private static AudioFrame Frame(int bytes, int timestampMs = 0) =>
        new(new byte[bytes], 48000, 2, SampleFormat.S16,
            TimeSpan.FromMilliseconds(timestampMs), TimeSpan.FromMilliseconds(20), bytes / 4);

    /// <summary>默认容量 60 帧 / 3 秒 / 100MB，与文档一致。</summary>
    [Fact]
    public void Defaults_MatchDocumentedPolicy()
    {
        var queue = new SampleQueue();

        queue.Capacity.Should().Be(60);
        queue.MaxDuration.Should().Be(TimeSpan.FromSeconds(3));
        queue.MaxBytes.Should().Be(100L * 1024 * 1024);
        queue.Count.Should().Be(0);
    }

    /// <summary>入队后计数加一，出队后减一。</summary>
    [Fact]
    public void EnqueueAndDequeue_UpdatesCount()
    {
        var queue = new SampleQueue(capacity: 8);

        queue.TryEnqueue(Frame(4)).Should().BeTrue();
        queue.TryEnqueue(Frame(4)).Should().BeTrue();
        queue.Count.Should().Be(2);

        queue.TryDequeue(out AudioFrame? first).Should().BeTrue();
        first.Should().NotBeNull();
        queue.Count.Should().Be(1);
    }

    /// <summary>出队保持先进先出顺序。</summary>
    [Fact]
    public void Dequeue_PreservesFifoOrder()
    {
        var queue = new SampleQueue(capacity: 8);
        queue.TryEnqueue(Frame(4, 10));
        queue.TryEnqueue(Frame(4, 20));

        queue.TryDequeue(out AudioFrame? first);
        queue.TryDequeue(out AudioFrame? second);

        first!.Timestamp.Should().Be(TimeSpan.FromMilliseconds(10));
        second!.Timestamp.Should().Be(TimeSpan.FromMilliseconds(20));
    }

    /// <summary>帧数达到容量时拒绝入队，且不改变计数。</summary>
    [Fact]
    public void TryEnqueue_WhenCountReachesCapacity_ReturnsFalse()
    {
        var queue = new SampleQueue(capacity: 2);
        queue.TryEnqueue(Frame(4));
        queue.TryEnqueue(Frame(4));

        queue.TryEnqueue(Frame(4)).Should().BeFalse();

        queue.Count.Should().Be(2);
    }

    /// <summary>已缓冲跨度达到时长上限时拒绝入队（判的是已缓冲跨度，不是加入新帧后的跨度）。</summary>
    [Fact]
    public void TryEnqueue_WhenBufferedSpanReachesDurationLimit_ReturnsFalse()
    {
        var queue = new SampleQueue(capacity: 64, maxDuration: TimeSpan.FromSeconds(1));
        queue.TryEnqueue(Frame(4, timestampMs: 0)).Should().BeTrue();
        queue.TryEnqueue(Frame(4, timestampMs: 1000)).Should().BeTrue();

        queue.TryEnqueue(Frame(4, timestampMs: 2000)).Should().BeFalse();
    }

    /// <summary>字节总量达到上限时拒绝入队。</summary>
    [Fact]
    public void TryEnqueue_WhenByteLimitReached_ReturnsFalse()
    {
        var queue = new SampleQueue(capacity: 64, maxBytes: 100);
        queue.TryEnqueue(Frame(100)).Should().BeTrue();

        queue.TryEnqueue(Frame(4)).Should().BeFalse();
    }

    /// <summary>出队后腾出空间，可再次入队（判据不是一次性熔断）。</summary>
    [Fact]
    public void TryEnqueue_AfterDequeue_SucceedsAgain()
    {
        var queue = new SampleQueue(capacity: 1);
        queue.TryEnqueue(Frame(4)).Should().BeTrue();
        queue.TryEnqueue(Frame(4)).Should().BeFalse();

        queue.TryDequeue(out _);

        queue.TryEnqueue(Frame(4)).Should().BeTrue();
    }

    /// <summary>Peek 不移除元素，空队列返回 null。</summary>
    [Fact]
    public void Peek_DoesNotRemoveFrame()
    {
        var queue = new SampleQueue(capacity: 4);
        queue.Peek().Should().BeNull();

        queue.TryEnqueue(Frame(4, 30));

        queue.Peek()!.Timestamp.Should().Be(TimeSpan.FromMilliseconds(30));
        queue.Count.Should().Be(1);
    }

    /// <summary>空队列出队返回 false 且 frame 为 null。</summary>
    [Fact]
    public void TryDequeue_OnEmptyQueue_ReturnsFalse()
    {
        var queue = new SampleQueue(capacity: 4);

        queue.TryDequeue(out AudioFrame? frame).Should().BeFalse();

        frame.Should().BeNull();
    }

    /// <summary>异步入队后可用同步出队取回同一帧。</summary>
    [Fact]
    public async Task EnqueueAsync_ThenTryDequeue_ReturnsSameFrame()
    {
        var queue = new SampleQueue(capacity: 4);
        AudioFrame frame = Frame(8, 40);

        await queue.EnqueueAsync(frame, TestContext.Current.CancellationToken);

        queue.TryDequeue(out AudioFrame? dequeued).Should().BeTrue();
        dequeued.Should().BeSameAs(frame);
    }

    /// <summary>异步出队取回先进队的帧。</summary>
    [Fact]
    public async Task DequeueAsync_ReturnsQueuedFrame()
    {
        var queue = new SampleQueue(capacity: 4);
        AudioFrame frame = Frame(8, 50);
        queue.TryEnqueue(frame);

        AudioFrame dequeued = await queue.DequeueAsync(TestContext.Current.CancellationToken);

        dequeued.Should().BeSameAs(frame);
        queue.Count.Should().Be(0);
    }

    /// <summary>Clear 释放所有残留帧并清空账本。</summary>
    [Fact]
    public void Clear_DisposesAllFrames()
    {
        var queue = new SampleQueue(capacity: 4);
        var owner = new TrackingOwner();
        var frame = new AudioFrame();
        frame.Reset(new byte[4], 48000, 2, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.Zero, 1, owner);
        queue.TryEnqueue(frame);

        queue.Clear();

        queue.Count.Should().Be(0);
        frame.IsDisposed.Should().BeTrue();
        owner.Disposed.Should().BeTrue();
    }

    /// <summary>Clear 传池时残留帧归还池而不是释放。</summary>
    [Fact]
    public void Clear_WithPool_ReturnsFramesToPool()
    {
        var queue = new SampleQueue(capacity: 4);
        var pool = new RecordingPool();
        AudioFrame frame = Frame(4);
        queue.TryEnqueue(frame);

        queue.Clear(pool);

        pool.Returned.Should().ContainSingle().Which.Should().BeSameAs(frame);
    }

    /// <summary>Complete 后出队仍可取到残留帧，取空后异步出队抛 ChannelClosedException。</summary>
    [Fact]
    public async Task Complete_DrainsRemainingFramesThenCloses()
    {
        var queue = new SampleQueue(capacity: 4);
        queue.TryEnqueue(Frame(4, 60));
        queue.Complete();

        queue.TryDequeue(out _).Should().BeTrue();

        var act = async () => await queue.DequeueAsync(TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<System.Threading.Channels.ChannelClosedException>();
    }

    /// <summary>Reset 恢复可写入状态，并清空账本。</summary>
    [Fact]
    public void Reset_ReopensCompletedQueue()
    {
        var queue = new SampleQueue(capacity: 4);
        queue.TryEnqueue(Frame(4, 70));
        queue.Complete();

        queue.Reset();

        queue.Count.Should().Be(0);
        queue.TryEnqueue(Frame(4, 80)).Should().BeTrue();
        queue.TryDequeue(out AudioFrame? frame).Should().BeTrue();
        frame!.Timestamp.Should().Be(TimeSpan.FromMilliseconds(80));
    }

    /// <summary>Reset 后容量判据沿用构造参数（不退回默认值）。</summary>
    [Fact]
    public void Reset_PreservesCapacity()
    {
        var queue = new SampleQueue(capacity: 2);
        queue.TryEnqueue(Frame(4));
        queue.TryEnqueue(Frame(4));
        queue.Reset();

        queue.Capacity.Should().Be(2);
        queue.TryEnqueue(Frame(4)).Should().BeTrue();
        queue.TryEnqueue(Frame(4)).Should().BeTrue();
        queue.TryEnqueue(Frame(4)).Should().BeFalse();
    }

    /// <summary>字节账本随出队回收：出队后可按原字节量重新入队。</summary>
    [Fact]
    public void ByteAccounting_IsReleasedOnDequeue()
    {
        var queue = new SampleQueue(capacity: 64, maxBytes: 100);
        queue.TryEnqueue(Frame(100)).Should().BeTrue();
        queue.TryDequeue(out _);

        queue.TryEnqueue(Frame(100)).Should().BeTrue();
    }

    /// <summary>可释放的所有者，用于验证 Clear 的释放路径。</summary>
    private sealed class TrackingOwner : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>记录归还行为的帧池替身。</summary>
    private sealed class RecordingPool : IFramePool<AudioFrame>
    {
        public List<AudioFrame> Returned { get; } = [];

        public AudioFrame Rent() => new();

        public void Return(AudioFrame item) => Returned.Add(item);
    }
}
