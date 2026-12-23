using LingFan.Media.Backends.Apple.Demuxer;

namespace LingFan.Media.Backends.Apple.Tests.Lifecycle;

/// <summary>原生操作协调器的取消、关闭与资源所有权不变量。</summary>
public sealed class NativeOperationCoordinatorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Close_StopsAdmissionCancelsActiveRead_AndReleasesAfterExit()
    {
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReadExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int cancels = 0;
        int releases = 0;
        bool readActive = false;
        bool releasedWhileActive = false;
        var coordinator = new NativeOperationCoordinator(
            () => Interlocked.Increment(ref cancels),
            () =>
            {
                releasedWhileActive = readActive;
                Interlocked.Increment(ref releases);
            });

        Task<int> read = coordinator.RunAsync(_ =>
        {
            readActive = true;
            readEntered.SetResult();
            allowReadExit.Task.GetAwaiter().GetResult();
            readActive = false;
            return 7;
        }, Ct);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Task close = coordinator.CloseAsync();
        cancels.Should().BeGreaterThan(0, "关闭必须直接取消阻塞的原生读取");
        Action startAfterClose = () => coordinator.RunAsync(_ => 0, Ct);
        startAfterClose.Should().Throw<InvalidOperationException>();
        releases.Should().Be(0, "在途原生读取退出前不得释放资源");

        allowReadExit.SetResult();
        await close.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await read);
        releases.Should().Be(1);
        releasedWhileActive.Should().BeFalse();
        coordinator.CloseAsync().Should().BeSameAs(close, "重复关闭共享同一资源释放任务");
        cancels.Should().Be(1, "协调器保证每次关闭只触发一次原生取消");
    }

    [Fact]
    public async Task CancelledRead_DisposesLatePacketBeforePublishingCancellation()
    {
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReadExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new NativeOperationCoordinator(() => { }, () => { });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var packet = new TrackedResult();
        int discarded = 0;

        Task<TrackedResult> read = coordinator.RunAsync(_ =>
        {
            readEntered.SetResult();
            allowReadExit.Task.GetAwaiter().GetResult();
            return packet;
        }, cts.Token, result =>
        {
            result.Disposed = true;
            Interlocked.Increment(ref discarded);
        });
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await cts.CancelAsync();
        allowReadExit.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await read);
        packet.Disposed.Should().BeTrue("调用方收到取消后不会取得结果，迟到包必须由实现释放");
        discarded.Should().Be(1);
    }

    [Fact]
    public async Task SyncCloseTimeout_KeepsResourcesUntilReadExits_AsyncCloseDoesNotBlockCaller()
    {
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReadExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int releases = 0;
        var coordinator = new NativeOperationCoordinator(() => { }, () => Interlocked.Increment(ref releases));
        _ = coordinator.RunAsync(_ =>
        {
            readEntered.SetResult();
            allowReadExit.Task.GetAwaiter().GetResult();
            return 0;
        }, Ct);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var closeWait = Task.Run(() => coordinator.WaitForClose(TimeSpan.FromMilliseconds(100)), Ct);
        (await closeWait.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Should().BeFalse();
        releases.Should().Be(0, "同步等待超时不等于原生调用已经退出");

        var asyncClose = coordinator.WaitForCloseAsync(TimeSpan.FromMilliseconds(100));
        (await asyncClose.WaitAsync(TimeSpan.FromSeconds(2), Ct)).Should().BeFalse();
        allowReadExit.SetResult();
        (await coordinator.WaitForCloseAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        releases.Should().Be(1);
    }

    [Fact]
    public async Task CancellationWinsOverNativeError_AndCloseStillCompletes()
    {
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new NativeOperationCoordinator(() => { }, () => { });
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var read = coordinator.RunAsync<int>(_ =>
        {
            readEntered.SetResult();
            cts.Token.WaitHandle.WaitOne();
            throw new InvalidDataException("native read failed after cancellation");
        }, cts.Token);
        await readEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await read);
        await coordinator.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task ReadFailure_DoesNotBlockFollowingReadOrClose()
    {
        int releases = 0;
        var coordinator = new NativeOperationCoordinator(() => { }, () => releases++);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            coordinator.RunAsync<int>(_ => throw new InvalidDataException("read failed"), Ct));

        (await coordinator.RunAsync(_ => 42, Ct)).Should().Be(42);
        await coordinator.CloseAsync().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        releases.Should().Be(1);
    }

    [Fact]
    public async Task Reopen_WaitsForOldReleaseBeforeStartingNewOperation()
    {
        int active = 0;
        int releases = 0;
        int maxActive = 0;
        var coordinator = new NativeOperationCoordinator(() => { }, () =>
        {
            releases++;
            active.Should().Be(0, "重开必须等旧会话资源释放完成");
        });

        Task Run() => coordinator.RunAsync(_ =>
        {
            int now = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, now);
            Interlocked.Decrement(ref active);
            return 0;
        }, Ct);

        await Run();
        await coordinator.CloseAsync();
        await coordinator.ReopenAsync(coordinator.RequestClose(), Ct);
        await Run();
        maxActive.Should().Be(1);
        releases.Should().Be(1);
    }

    [Fact]
    public async Task Reopen_OldQueuedReadCannotTouchNewGeneration_AndLatePacketIsDiscarded()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldPacket = new TrackedResult();
        int releases = 0;
        int oldQueuedRuns = 0;
        int discarded = 0;
        var coordinator = new NativeOperationCoordinator(() => { }, () => releases++);

        Task<TrackedResult> first = coordinator.RunAsync(_ =>
        {
            firstEntered.SetResult();
            allowFirstExit.Task.GetAwaiter().GetResult();
            return oldPacket;
        }, Ct, result =>
        {
            result.Disposed = true;
            discarded++;
        });
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Task<TrackedResult> queuedOld = coordinator.RunAsync(_ =>
        {
            oldQueuedRuns++;
            return new TrackedResult();
        }, Ct);

        Task oldClose = coordinator.RequestClose();
        allowFirstExit.SetResult();
        await coordinator.ReopenAsync(oldClose, Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await queuedOld);
        oldQueuedRuns.Should().Be(0, "新会话接管后，排队旧读不得再访问新 reader");
        oldPacket.Disposed.Should().BeTrue();
        discarded.Should().Be(1);
        releases.Should().Be(1);

        (await coordinator.RunAsync(_ => 9, Ct)).Should().Be(9, "新会话资源建立后才能接受新读取");
    }

    [Fact]
    public async Task ReopenedOpenCore_RunsAfterOldRelease_NotConcurrentWithIt()
    {
        var releaseEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowReleaseExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool releaseActive = false;
        bool openWhileReleaseActive = false;
        var coordinator = new NativeOperationCoordinator(() => { }, () =>
        {
            releaseActive = true;
            releaseEntered.SetResult();
            allowReleaseExit.Task.GetAwaiter().GetResult();
            releaseActive = false;
        });
        await coordinator.RunAsync(_ => 1, Ct);
        Task oldClose = coordinator.RequestClose();
        Task<int> open = coordinator.RunReopenedAsync(oldClose, _ =>
        {
            openWhileReleaseActive = releaseActive;
            return 2;
        }, Ct);
        await releaseEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        open.IsCompleted.Should().BeFalse("旧资源仍在释放时，新 OpenCore 不得开始");
        allowReleaseExit.SetResult();
        (await open.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Should().Be(2);
        openWhileReleaseActive.Should().BeFalse();
    }

    private sealed class TrackedResult
    {
        public bool Disposed { get; set; }
    }
}
