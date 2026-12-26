using System.Diagnostics;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;

namespace LingFan.Media.Playback.Tests.Fallback;

/// <summary>
/// 回退包装播放器的生命周期竞态：释放后的调用拒绝、在途打开与释放的收敛、并发打开的串行化。
/// </summary>
public sealed class FallbackMediaPlayerLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>同步 Dispose 后再次 OpenAsync 抛 ObjectDisposedException，不再创建候选后端。</summary>
    [Fact]
    public async Task OpenAsync_AfterDispose_ThrowsObjectDisposedException()
    {
        var fixture = new LifecycleFixture();
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var inner = fixture.Composer.Created[0];

        player.Dispose();

        inner.DisposeCount.Should().Be(1);
        var createdBefore = fixture.Composer.Created.Count;
        Func<Task> open = () => player.OpenAsync(new TestMediaSource("b.mp4"), Ct);
        await open.Should().ThrowAsync<ObjectDisposedException>();
        fixture.Composer.Created.Should().HaveCount(createdBefore, "已释放实例不得再创建后端候选");

        Func<Task> play = () => player.PlayAsync();
        await play.Should().ThrowAsync<ObjectDisposedException>();
        Func<Task> seek = () => player.SeekAsync(TimeSpan.Zero, Ct);
        await seek.Should().ThrowAsync<ObjectDisposedException>();

        player.Volume = 0.5f;
        player.Volume.Should().Be(0.5f, "已释放后端不再接收设置，本地偏好仍可保存");
    }

    /// <summary>预取消令牌的会话操作抛取消异常且不占住在途名额，后续换源与释放不被永久阻塞。</summary>
    [Fact]
    public async Task PreCanceledOperation_DoesNotLeakActiveSlotOrBlockReopenAndDispose()
    {
        var fixture = new LifecycleFixture();
        var player = fixture.CreatePlayer();
        try
        {
            await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();

            Func<Task> seek = () => player.SeekAsync(TimeSpan.FromSeconds(1), canceled.Token);
            await seek.Should().ThrowAsync<OperationCanceledException>();
            Func<Task> stop = () => player.StopAsync(canceled.Token);
            await stop.Should().ThrowAsync<OperationCanceledException>();

            await player.OpenAsync(new TestMediaSource("b.mp4"), Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
            await player.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
            fixture.Composer.Created.Should().HaveCount(2);
        }
        finally
        {
            player.Dispose();
        }
    }

    /// <summary>异步 DisposeAsync 后再次 OpenAsync 抛 ObjectDisposedException。</summary>
    [Fact]
    public async Task OpenAsync_AfterDisposeAsync_ThrowsObjectDisposedException()
    {
        var fixture = new LifecycleFixture();
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var inner = fixture.Composer.Created[0];

        await player.DisposeAsync();

        inner.DisposeAsyncCount.Should().Be(1);
        var createdBefore = fixture.Composer.Created.Count;
        Func<Task> open = () => player.OpenAsync(new TestMediaSource("b.mp4"), Ct);
        await open.Should().ThrowAsync<ObjectDisposedException>();
        fixture.Composer.Created.Should().HaveCount(createdBefore);

        Func<Task> pause = () => player.PauseAsync();
        await pause.Should().ThrowAsync<ObjectDisposedException>();
        Func<Task> stop = () => player.StopAsync(Ct);
        await stop.Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>从未打开就释放的实例同样拒绝 OpenAsync。</summary>
    [Fact]
    public async Task OpenAsync_AfterDisposeBeforeAnyOpen_ThrowsObjectDisposedException()
    {
        var fixture = new LifecycleFixture();
        var player = fixture.CreatePlayer();
        await player.DisposeAsync();

        Func<Task> open = () => player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        await open.Should().ThrowAsync<ObjectDisposedException>();
        fixture.Composer.Created.Should().BeEmpty();
    }

    /// <summary>
    /// OpenAsync 被后端打开门闩挡住时 DisposeAsync 不得提前完成；放行后候选被释放、不成为活动后端、不重新接线事件。
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhileOpenInFlight_ReleasesCandidateAndNeverRevives()
    {
        var fixture = new LifecycleFixture();
        var gated = new ControllableMediaPlayer("Alpha", gated: true);
        fixture.Composer.Selector = _ => gated;
        var player = fixture.CreatePlayer();
        var stateEvents = 0;
        player.StateChanged += (_, _) => stateEvents++;

        var open = player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        await gated.OpenStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var dispose = player.DisposeAsync().AsTask();
        try
        {
            await Task.Delay(100, Ct);
            dispose.IsCompleted.Should().BeFalse("在途 Open 未收敛前 DisposeAsync 不得提前完成");
        }
        finally
        {
            gated.ReleaseOpen();
        }

        Func<Task> openAct = () => open;
        await openAct.Should().ThrowAsync<ObjectDisposedException>();
        await dispose.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        gated.IsDisposed.Should().BeTrue("释放期间打开成功的候选必须自行释放");
        player.State.Should().Be(MediaState.Stopped);
        player.Session.Should().BeNull();
        Func<Task> play = () => player.PlayAsync();
        await play.Should().ThrowAsync<ObjectDisposedException>();

        gated.RaiseStateChanged(MediaState.Playing, MediaState.Paused);
        stateEvents.Should().Be(0, "已释放实例不得重新接线事件");
    }

    /// <summary>同步 Dispose 遇到在途 Open 时立即返回，不阻塞线程；放行后由 Open 收尾路径释放候选并抛 ODE。</summary>
    [Fact]
    public async Task Dispose_WhileOpenInFlight_OpenSelfReleasesCandidate()
    {
        var fixture = new LifecycleFixture();
        var gated = new ControllableMediaPlayer("Alpha", gated: true);
        fixture.Composer.Selector = _ => gated;
        var player = fixture.CreatePlayer();

        var open = player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        await gated.OpenStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        try
        {
            player.Dispose();
        }
        finally
        {
            gated.ReleaseOpen();
        }

        Func<Task> openAct = () => open;
        await openAct.Should().ThrowAsync<ObjectDisposedException>();

        gated.IsDisposed.Should().BeTrue("在途 Open 完成后必须自行释放候选");
        player.State.Should().Be(MediaState.Stopped);
        player.Session.Should().BeNull();
        Func<Task> play = () => player.PlayAsync();
        await play.Should().ThrowAsync<ObjectDisposedException>();
    }

    /// <summary>
    /// 两次并发 OpenAsync 串行执行：第二次等待第一次完成后按换源语义释放前一个后端并替换为新后端，不互相覆盖。
    /// </summary>
    [Fact]
    public async Task OpenAsync_ConcurrentCalls_SerializeAndSecondReplacesFirst()
    {
        var fixture = new LifecycleFixture();
        var players = new List<ControllableMediaPlayer>();
        fixture.Composer.Selector = _ =>
        {
            lock (players)
            {
                var created = new ControllableMediaPlayer($"Alpha#{players.Count + 1}", gated: players.Count == 0);
                players.Add(created);
                return created;
            }
        };
        var player = fixture.CreatePlayer();
        var open1 = player.OpenAsync(new TestMediaSource("one.mp4"), Ct);
        await WaitForCreatedAsync(players, 1);
        ControllableMediaPlayer first;
        lock (players)
            first = players[0];
        await first.OpenStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var open2 = player.OpenAsync(new TestMediaSource("two.mp4"), Ct);
        try
        {
            await Task.Delay(150, Ct);
            lock (players)
                players.Should().HaveCount(1, "第二次打开必须等待第一次完成后才开始创建候选");
        }
        finally
        {
            first.ReleaseOpen();
        }

        await Task.WhenAll(open1, open2).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        ControllableMediaPlayer second;
        lock (players)
        {
            players.Should().HaveCount(2);
            first = players[0];
            second = players[1];
        }
        first.DisposeAsyncCount.Should().Be(1, "被换下的后端必须释放");
        first.DisposeCount.Should().Be(0);
        second.IsDisposed.Should().BeFalse();
        player.State.Should().Be(MediaState.Playing);
        player.Session.Should().BeSameAs(second.Session);
        second.State.Should().Be(MediaState.Playing);
    }

    /// <summary>并发打开中第一个失败并释放候选后，等待中的第二个仍能继续打开并成为唯一活动后端。</summary>
    [Fact]
    public async Task OpenAsync_ConcurrentCalls_FirstFails_SecondStillOpens()
    {
        var fixture = new LifecycleFixture(registerBeta: false);
        var players = new List<ControllableMediaPlayer>();
        fixture.Composer.Selector = _ =>
        {
            lock (players)
            {
                var isFirst = players.Count == 0;
                var created = new ControllableMediaPlayer(
                    $"Alpha#{players.Count + 1}",
                    gated: isFirst,
                    openFailure: isFirst ? new IOException("首个候选打不开") : null);
                players.Add(created);
                return created;
            }
        };
        var player = fixture.CreatePlayer();
        var open1 = player.OpenAsync(new TestMediaSource("one.mp4"), Ct);
        await WaitForCreatedAsync(players, 1);
        ControllableMediaPlayer first;
        lock (players)
            first = players[0];
        await first.OpenStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var open2 = player.OpenAsync(new TestMediaSource("two.mp4"), Ct);
        try
        {
            await Task.Delay(150, Ct);
            lock (players)
                players.Should().HaveCount(1, "第二次打开必须等待第一次的失败收尾");
        }
        finally
        {
            first.ReleaseOpen();
        }

        Func<Task> firstAct = () => open1;
        await firstAct.Should().ThrowAsync<MediaBackendUnsupportedException>();
        await open2.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        ControllableMediaPlayer second;
        lock (players)
        {
            players.Should().HaveCount(2);
            first = players[0];
            second = players[1];
        }
        first.DisposeAsyncCount.Should().Be(1, "失败的候选必须释放");
        second.IsDisposed.Should().BeFalse();
        player.State.Should().Be(MediaState.Playing);
        player.Session.Should().BeSameAs(second.Session);
    }

    /// <summary>换源必须等待旧播放器的同步调用入口返回，之后才能释放该实例。</summary>
    [Fact]
    public async Task OpenAsync_WhilePlayIsEntering_DoesNotDisposeActivePlayerEarly()
    {
        var fixture = new LifecycleFixture();
        fixture.Composer.Selector = _ => new ControllableMediaPlayer("Alpha") { GatePlayEntry = true };
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var first = fixture.Composer.Created[0];
        var play = Task.Factory.StartNew(
            () => player.PlayAsync(), Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await first.PlayStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var reopen = Task.Factory.StartNew(
            () => player.OpenAsync(new TestMediaSource("b.mp4"), Ct),
            Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        first.DisposeAsyncCount.Should().Be(0);
        first.ReleasePlay();
        await play.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await reopen.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        fixture.Composer.Created.Should().HaveCount(2);
        first.DisposeAsyncCount.Should().Be(1);
        player.Session.Should().BeSameAs(fixture.Composer.Created[1].Session);
    }

    /// <summary>释放与旧播放器同步调用入口互斥，不把仍在使用的后端提前销毁。</summary>
    [Fact]
    public async Task Dispose_WhilePlayIsEntering_DoesNotDisposeActivePlayerEarly()
    {
        var fixture = new LifecycleFixture();
        fixture.Composer.Selector = _ => new ControllableMediaPlayer("Alpha") { GatePlayEntry = true };
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var first = fixture.Composer.Created[0];
        var play = Task.Factory.StartNew(
            () => player.PlayAsync(), Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await first.PlayStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var dispose = Task.Run(player.Dispose, Ct);
        first.DisposeCount.Should().Be(0);
        first.ReleasePlay();
        await play.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await dispose.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await WaitForDisposeAsync(first);

        first.DisposeCount.Should().Be(1);
        play.IsCompletedSuccessfully.Should().BeTrue();
    }

    /// <summary>换源等待已经返回的旧定位任务完成，再释放对应后端。</summary>
    [Fact]
    public async Task OpenAsync_WhileSeekInFlight_WaitsBeforeDisposingOldBackend()
    {
        var fixture = new LifecycleFixture();
        fixture.Composer.Selector = _ => new ControllableMediaPlayer("Alpha") { GateSeekCompletion = true };
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var first = fixture.Composer.Created[0];
        var seek = player.SeekAsync(TimeSpan.FromSeconds(2), Ct);
        await first.SeekStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var reopen = Task.Factory.StartNew(
            () => player.OpenAsync(new TestMediaSource("b.mp4"), Ct),
            Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        first.DisposeAsyncCount.Should().Be(0);
        first.ReleaseSeek();
        await seek.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await reopen.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        first.DisposeAsyncCount.Should().Be(1);
        fixture.Composer.Created.Should().HaveCount(2);
        player.Session.Should().BeSameAs(fixture.Composer.Created[1].Session);
    }

    /// <summary>异步释放等待旧定位完成，不让未完成任务访问已销毁后端。</summary>
    [Fact]
    public async Task DisposeAsync_WhileSeekInFlight_WaitsBeforeDisposingOldBackend()
    {
        var fixture = new LifecycleFixture();
        fixture.Composer.Selector = _ => new ControllableMediaPlayer("Alpha") { GateSeekCompletion = true };
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var first = fixture.Composer.Created[0];
        var seek = player.SeekAsync(TimeSpan.FromSeconds(2), Ct);
        await first.SeekStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var dispose = player.DisposeAsync().AsTask();
        first.DisposeAsyncCount.Should().Be(0);
        first.ReleaseSeek();
        await seek.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await dispose.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        first.DisposeAsyncCount.Should().Be(1);
    }

    /// <summary>同步释放不等待在途定位，由后续收尾释放旧后端。</summary>
    [Fact]
    public async Task Dispose_WhileSeekInFlight_ReturnsAndReleasesAfterCompletion()
    {
        var fixture = new LifecycleFixture();
        fixture.Composer.Selector = _ => new ControllableMediaPlayer("Alpha") { GateSeekCompletion = true };
        var player = fixture.CreatePlayer();
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var first = fixture.Composer.Created[0];
        var seek = player.SeekAsync(TimeSpan.FromSeconds(2), Ct);
        await first.SeekStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        player.Dispose();
        first.DisposeCount.Should().Be(0);
        first.ReleaseSeek();
        await seek.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await WaitForDisposeAsync(first);

        first.DisposeCount.Should().Be(1);
    }

    /// <summary>旧会话定位未完成时，已转发事件中的新会话播放调用不被旧操作阻塞。</summary>
    [Fact]
    public async Task PositionChanged_DuringOldSeek_AllowsCurrentSessionPlay()
    {
        var fixture = new LifecycleFixture();
        fixture.Composer.Selector = _ => new ControllableMediaPlayer("Alpha") { GateSeekCompletion = true };
        var player = fixture.CreatePlayer();
        var callbackFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ControllableMediaPlayer? second = null;
        player.PositionChanged += (_, _) =>
        {
            if (second is null) return;
            player.PlayAsync().GetAwaiter().GetResult();
            callbackFinished.TrySetResult();
        };
        await player.OpenAsync(new TestMediaSource("a.mp4"), Ct);
        var first = fixture.Composer.Created[0];
        var seek = player.SeekAsync(TimeSpan.FromSeconds(2), Ct);
        await first.SeekStarted.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var reopen = Task.Factory.StartNew(
            () => player.OpenAsync(new TestMediaSource("b.mp4"), Ct),
            Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        first.ReleaseSeek();
        await reopen.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        second = fixture.Composer.Created[1];

        second.RaisePositionChanged(TimeSpan.FromSeconds(1));
        await callbackFinished.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await seek.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        first.DisposeAsyncCount.Should().Be(1);
        second.IsDisposed.Should().BeFalse();
    }

    private static async Task WaitForDisposeAsync(ControllableMediaPlayer player)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (player.DisposeCount == 0)
            await Task.Delay(10, timeout.Token);
    }

    private static async Task WaitForCreatedAsync(List<ControllableMediaPlayer> players, int expected)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            lock (players)
            {
                if (players.Count >= expected)
                    return;
            }
            if (sw.Elapsed > TimeSpan.FromSeconds(5))
                throw new TimeoutException($"后端候选在超时前未创建到 {expected} 个");
            await Task.Delay(10, Ct);
        }
    }
}
