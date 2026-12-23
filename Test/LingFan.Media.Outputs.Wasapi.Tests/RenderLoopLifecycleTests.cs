using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Outputs.Wasapi.Tests;

/// <summary>
/// WASAPI 渲染循环关闭契约：释放后提交立即失败、提交与释放并发线性化、
/// 未消费工作项归还快照缓冲并唤醒等待方。
/// </summary>
public sealed class RenderLoopLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>释放后 Submit/SubmitBatch 立即抛 ObjectDisposedException，不租借缓冲、不等待。</summary>
    [Fact]
    public async Task Submit_AfterDispose_ThrowsObjectDisposedExceptionWithoutRentingOrWaiting()
    {
        var ct = Ct;
        var pool = new TrackingArrayPool();
        var loop = CreateLoop(pool);
        loop.Dispose();

        var submit = Task.Run(() => loop.Submit(Frame()), ct);
        var batch = Task.Run(() => loop.SubmitBatch(new[] { Frame(), Frame() }), ct);
        var batchWithToken = Task.Run(() => loop.SubmitBatch(new[] { Frame() }, ct), ct);

        await AssertThrowsDisposedAsync(submit, ct);
        await AssertThrowsDisposedAsync(batch, ct);
        await AssertThrowsDisposedAsync(batchWithToken, ct);

        pool.RentCount.Should().Be(0, "释放后的提交不得租借 PCM 缓冲");
        pool.ReturnCount.Should().Be(0);
        pool.OutstandingCount.Should().Be(0);
    }

    /// <summary>无渲染线程时提交与 Dispose 并发竞争：所有提交方在超时内以关闭异常收敛，租借缓冲全部归还。</summary>
    [Fact]
    public async Task ConcurrentSubmitAndDispose_NoRenderThread_AllSubmittersConvergeAndBuffersReturned()
    {
        var ct = Ct;
        for (int iteration = 0; iteration < 50; iteration++)
        {
            var pool = new TrackingArrayPool();
            var loop = CreateLoop(pool);
            using var start = new ManualResetEventSlim(false);
            int disposedCount = 0;

            var tasks = new Task[6];
            for (int i = 0; i < 4; i++)
            {
                var frame = Frame();
                tasks[i] = Task.Run(() =>
                {
                    start.Wait(ct);
                    try
                    {
                        loop.Submit(frame);
                    }
                    catch (ObjectDisposedException)
                    {
                        Interlocked.Increment(ref disposedCount);
                    }
                }, ct);
            }
            tasks[4] = Task.Run(() =>
            {
                start.Wait(ct);
                try
                {
                    loop.SubmitBatch(new[] { Frame(), Frame() });
                }
                catch (ObjectDisposedException)
                {
                    Interlocked.Increment(ref disposedCount);
                }
            }, ct);
            tasks[5] = Task.Run(() =>
            {
                start.Wait(ct);
                loop.Dispose();
            }, ct);

            start.Set();
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5), ct);

            disposedCount.Should().Be(5, "每个提交入口都应在关闭路径以 ObjectDisposedException 收尾");
            pool.RentCount.Should().Be(pool.ReturnCount, "所有租借的 PCM 缓冲必须归还");
            pool.OutstandingCount.Should().Be(0);
        }
    }

    /// <summary>无渲染线程时已入队未消费的帧由 Dispose 清理：等待方以 ObjectDisposedException 退出，缓冲归还。</summary>
    [Fact]
    public async Task Dispose_WithQueuedFrameWithoutRenderThread_WakesWaiterAndReturnsBuffer()
    {
        var ct = Ct;
        var pool = new TrackingArrayPool();
        var loop = CreateLoop(pool);

        var submit = Task.Run(() => loop.Submit(Frame()), ct);
        await WaitUntilAsync(() => loop.PendingItemCount >= 1, ct, "帧工作项入队");
        submit.IsCompleted.Should().BeFalse("无渲染线程时帧等待 Dispose 唤醒");

        loop.Dispose();

        await AssertThrowsDisposedAsync(submit, ct);
        pool.RentCount.Should().Be(1);
        pool.ReturnCount.Should().Be(1);
        pool.OutstandingCount.Should().Be(0);
    }

    /// <summary>取消令牌触发的等待放弃按正常返回处理，不把取消当作失败；释放时仍归还已入队帧的快照缓冲。</summary>
    [Fact]
    public void SubmitBatch_CancelledToken_ReturnsNormallyAndDisposeReturnsBuffers()
    {
        var pool = new TrackingArrayPool();
        var loop = CreateLoop(pool);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => loop.SubmitBatch(new[] { Frame(), Frame() }, cts.Token);

        act.Should().NotThrow();
        pool.RentCount.Should().Be(2);
        loop.Dispose();
        pool.ReturnCount.Should().Be(2);
        pool.OutstandingCount.Should().Be(0);
    }

    /// <summary>运行中的渲染线程被控制项阻塞时已入队的帧，在 Dispose 后以关闭异常收敛、归还缓冲并正常退出线程。</summary>
    [Fact]
    public async Task RunningRenderThread_DisposeWithQueuedFrames_AllSubmittersConvergeAndBuffersReturned()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Skip("WASAPI 渲染线程依赖 Windows COM 单元。");

        var ct = Ct;
        for (int iteration = 0; iteration < 5; iteration++)
        {
            var pool = new TrackingArrayPool();
            var loop = CreateLoop(pool);
            loop.EnsureRenderThread();

            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var blocker = Task.Run(() => loop.RunControl(() =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10), ct);
            }), ct);

            try
            {
                entered.Wait(TimeSpan.FromSeconds(5), ct).Should().BeTrue();

                var submit = Task.Run(() => loop.Submit(Frame()), ct);
                var batch = Task.Run(() => loop.SubmitBatch(new[] { Frame(), Frame() }), ct);
                await WaitUntilAsync(() => loop.PendingItemCount >= 3, ct, "帧工作项入队");
                submit.IsCompleted.Should().BeFalse();
                batch.IsCompleted.Should().BeFalse();

                var dispose = Task.Run(() => loop.Dispose(), ct);
                await WaitUntilAsync(() => loop.IsDisposed, ct, "Dispose 置释放标志");
                release.Set();

                await blocker.WaitAsync(TimeSpan.FromSeconds(10), ct);
                await AssertThrowsDisposedAsync(submit, ct);
                await AssertThrowsDisposedAsync(batch, ct);
                await dispose.WaitAsync(TimeSpan.FromSeconds(10), ct);

                pool.RentCount.Should().Be(3);
                pool.ReturnCount.Should().Be(3);
                pool.OutstandingCount.Should().Be(0);

                var rentCountAfterDispose = pool.RentCount;
                await AssertThrowsDisposedAsync(Task.Run(() => loop.Submit(Frame()), ct), ct);
                await AssertThrowsDisposedAsync(Task.Run(() => loop.SubmitBatch(new[] { Frame() }), ct), ct);
                pool.RentCount.Should().Be(rentCountAfterDispose, "释放后提交不得租借缓冲");
            }
            finally
            {
                release.Set();
                loop.Dispose();
            }
        }
    }

    private static WasapiRenderLoop CreateLoop(TrackingArrayPool pool) =>
        new(new WasapiOptions(), NullLogger<WasapiOutput>.Instance, pool);

    private static AudioFrame Frame() =>
        new(new byte[16], 48000, 2, SampleFormat.S16, TimeSpan.Zero, TimeSpan.FromMilliseconds(1), 4);

    private static async Task AssertThrowsDisposedAsync(Task task, CancellationToken ct)
    {
        var act = async () => await task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct, string context)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > 5000)
                throw new TimeoutException($"等待条件超时：{context}");
            await Task.Delay(10, ct);
        }
    }

    /// <summary>可观察租借与归还的数组池包装：记录未归还缓冲，检测重复归还。</summary>
    private sealed class TrackingArrayPool : ArrayPool<byte>
    {
        private readonly ArrayPool<byte> _inner = ArrayPool<byte>.Shared;
        private readonly ConcurrentDictionary<byte[], byte> _outstanding = new(ReferenceComparer.Instance);
        private int _rentCount;
        private int _returnCount;

        public int RentCount => Volatile.Read(ref _rentCount);

        public int ReturnCount => Volatile.Read(ref _returnCount);

        public int OutstandingCount => _outstanding.Count;

        public override byte[] Rent(int minimumLength)
        {
            byte[] buffer = _inner.Rent(minimumLength);
            if (!_outstanding.TryAdd(buffer, 0))
                throw new InvalidOperationException("数组池重复租借同一缓冲。");
            Interlocked.Increment(ref _rentCount);
            return buffer;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            if (!_outstanding.TryRemove(array, out _))
                throw new InvalidOperationException("数组池收到未租借或重复归还的缓冲。");
            Interlocked.Increment(ref _returnCount);
            _inner.Return(array, clearArray);
        }
    }

    private sealed class ReferenceComparer : IEqualityComparer<byte[]>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(byte[]? x, byte[]? y) => ReferenceEquals(x, y);

        public int GetHashCode(byte[] obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
