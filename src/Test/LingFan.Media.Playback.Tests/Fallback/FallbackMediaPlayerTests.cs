using System.Collections.Concurrent;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Playback.Tests.Fakes;
using AudioFakes = LingFan.Media.Playback.Tests.Fakes.Audio;
using VideoFakes = LingFan.Media.Playback.Tests.Fakes.Video;

namespace LingFan.Media.Playback.Tests.Fallback
{
    /// <summary>
    /// 后端回退调度器的单元测试。
    /// </summary>
    /// <remarks>
    /// <para>回退是本模块最容易「看起来能用」的地方：首个后端总是能打开文件，
    /// 所以顺序错、记忆错、失败不换手这些问题在正常路径上完全不显形，
    /// 只有在某些格式必须靠后面的后端时才暴露，而那时用户已经在播不出片了。</para>
    /// <para>用例因此把「试了哪些后端、顺序如何、失败后是否释放、记忆是否命中并写回」
    /// 逐条钉死，且刻意让首个后端失败——这是唯一能让回退真正跑起来的形态。</para>
    /// </remarks>
    public sealed class FallbackMediaPlayerTests
    {
        /// <summary>构造一个最小字幕帧，只用于验证事件通道是否透传。</summary>
        private static SubtitleFrame NewSubtitle()
            => new("hi", TimeSpan.Zero, TimeSpan.FromSeconds(1));

        /// <summary>首个后端失败时按注册序换下一个，最终用命中的后端打开。</summary>
        [Fact]
        public async Task OpenAsync_FirstBackendFails_UsesNextInRegistrationOrder()
        {
            var fixture = new Fixture();
            fixture.Composer.Selector = demuxer => demuxer switch
            {
                AlphaDemuxerFactory => fixture.Player("Alpha", new InvalidOperationException("alpha 打不开")),
                BetaDemuxerFactory => fixture.Player("Beta"),
                _ => null,
            };

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Composer.Created.Select(p => p.BackendName).Should().Equal("Alpha", "Beta");
            player.State.Should().Be(MediaState.Playing);
        }

        /// <summary>失败的后端必须被异步释放，否则每次回退都漏一份原生资源。</summary>
        /// <remarks>
        /// 回退是「同一份文件被多个后端各打开一次」的路径，泄漏在这里会被放大成
        /// 打开十次就留下十份解码器与解封装器。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_FailedBackend_IsDisposedBeforeNextAttempt()
        {
            var fixture = new Fixture();
            fixture.Composer.Selector = demuxer => demuxer switch
            {
                AlphaDemuxerFactory => fixture.Player("Alpha", new InvalidOperationException("alpha 打不开")),
                BetaDemuxerFactory => fixture.Player("Beta"),
                _ => null,
            };

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Composer.Created[0].IsDisposed.Should().BeTrue();
            fixture.Composer.Created[1].IsDisposed.Should().BeFalse();
        }

        /// <summary>全部后端失败时抛出后端不支持异常，并把状态登记为错误终态。</summary>
        /// <remarks>
        /// 失败必须同时走「异常」与「事件」两条通道：调用方可能只订阅事件（UI 场景），
        /// 也可能只 await（脚本场景）。任一路径静默都会让人误以为文件已就绪。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_AllBackendsFail_ThrowsAndReportsErrorState()
        {
            var fixture = new Fixture();
            fixture.Composer.Selector = demuxer => fixture.Player(
                BackendGrouping.NameOf(demuxer), new InvalidOperationException("打不开"));

            MediaErrorEventArgs? reported = null;
            await using var player = fixture.CreatePlayer();
            player.ErrorOccurred += (_, e) => reported = e;

            var act = () => player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            await act.Should().ThrowAsync<MediaBackendUnsupportedException>();
            player.State.Should().Be(MediaState.Error);
            reported.Should().NotBeNull();
            reported!.ErrorCode.Should().Be(MediaErrorCode.SourceOpenFailed);
            reported.IsFatal.Should().BeTrue();
        }

        /// <summary>没有任何后端时立即失败，不进入尝试循环。</summary>
        [Fact]
        public async Task OpenAsync_NoBackends_ThrowsWithoutCreatingAnything()
        {
            var fixture = new Fixture(registerBackends: false);

            await using var player = fixture.CreatePlayer();
            var act = () => player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            await act.Should().ThrowAsync<MediaBackendUnsupportedException>();
            fixture.Composer.ExplicitCreateCount.Should().Be(0);
        }

        /// <summary>同一文件第二次打开时直接从上次命中的后端起试，不再从零开始。</summary>
        /// <remarks>
        /// 这是「单次判断回退」的全部价值所在：只在首次为某个源付出失败代价，
        /// 后续直接命中。若每次都从零试，坏后端会长期拖慢所有播放。
        /// 用例让首次由第二个后端胜出、且首个后端随后恢复可用——只有记忆生效时
        /// 第二次才会仍然落在第二个后端的单次尝试上。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_SecondOpenOfSameSource_StartsFromRememberedBackend()
        {
            var fixture = new Fixture();
            var alphaFails = true;
            fixture.Composer.Selector = demuxer =>
            {
                var name = BackendGrouping.NameOf(demuxer);
                return fixture.Player(name, name == "Alpha" && alphaFails ? new InvalidOperationException("alpha 打不开") : null);
            };
            var source = new TestMediaSource("same.mp4");

            await using (var warmup = fixture.CreatePlayer())
            {
                await warmup.OpenAsync(source, TestContext.Current.CancellationToken);
            }

            alphaFails = false;
            fixture.Composer.Created.Clear();

            await using var second = fixture.CreatePlayer();
            await second.OpenAsync(source, TestContext.Current.CancellationToken);

            fixture.Composer.Created.Should().ContainSingle();
            fixture.Composer.Created[0].BackendName.Should().Be("Beta");
        }

        /// <summary>记忆中的后端起手失败时环绕到其余后端，记忆失效不会让文件彻底打不开。</summary>
        /// <remarks>
        /// 记忆只是起点不是白名单：同一格式换了文件、或后端临时不可用，
        /// 都必须还能落到别的后端上。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_RememberedBackendFails_WrapsAroundToOthers()
        {
            var fixture = new Fixture();
            var alphaFails = true;
            var betaFails = false;
            fixture.Composer.Selector = demuxer =>
            {
                var name = BackendGrouping.NameOf(demuxer);
                var fails = name == "Alpha" ? alphaFails : betaFails;
                return fixture.Player(name, fails ? new InvalidOperationException($"{name} 打不开") : null);
            };
            var source = new TestMediaSource("same.mp4");

            await using (var warmup = fixture.CreatePlayer())
            {
                await warmup.OpenAsync(source, TestContext.Current.CancellationToken);
            }

            alphaFails = false;
            betaFails = true;
            fixture.Composer.Created.Clear();

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(source, TestContext.Current.CancellationToken);

            fixture.Composer.Created.Select(p => p.BackendName).Should().Equal("Beta", "Alpha");
            player.State.Should().Be(MediaState.Playing);
        }

        /// <summary>配置了首选后端时，从它起试，而不是从注册序第一个起。</summary>
        [Fact]
        public async Task OpenAsync_PreferredBackend_StartsFromThatBackend()
        {
            var fixture = new Fixture(preferredBackend: "Beta");

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Composer.Created.Should().ContainSingle();
            fixture.Composer.Created[0].BackendName.Should().Be("Beta");
        }

        /// <summary>首选后端优先于已建立的回退记忆。</summary>
        [Fact]
        public async Task OpenAsync_PreferredBackend_OverridesRememberedBackend()
        {
            var fixture = new Fixture(preferredBackend: "Beta");
            var source = new TestMediaSource("same.mp4");
            // 两组记忆都指向 Alpha（索引 0），偏好指向 Beta（索引 1）。
            fixture.Cache["same.mp4"] = 0;
            fixture.FormatCache[new FormatKey(ContainerFormat.MP4, VideoCodec.H264)] = 0;
            fixture.Detector.Profile = new MediaFormatProfile(ContainerFormat.MP4, VideoCodec.H264);

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(source, TestContext.Current.CancellationToken);

            fixture.Composer.Created[0].BackendName.Should().Be("Beta");
        }

        /// <summary>首选后端打不开时环绕到其余后端，偏好不是白名单。</summary>
        [Fact]
        public async Task OpenAsync_PreferredBackendFails_WrapsAroundToOthers()
        {
            var fixture = new Fixture(preferredBackend: "Beta");
            fixture.Composer.Selector = demuxer => demuxer switch
            {
                BetaDemuxerFactory => fixture.Player("Beta", new InvalidOperationException("beta 打不开")),
                AlphaDemuxerFactory => fixture.Player("Alpha"),
                _ => null,
            };

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Composer.Created.Select(p => p.BackendName).Should().Equal("Beta", "Alpha");
            player.State.Should().Be(MediaState.Playing);
        }

        /// <summary>首选后端名未注册时按无偏好处理，仍能正常打开。</summary>
        [Fact]
        public async Task OpenAsync_UnknownPreferredBackend_FallsBackToNormalOrder()
        {
            var fixture = new Fixture(preferredBackend: "Nonexistent");

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Composer.Created.Should().ContainSingle();
            fixture.Composer.Created[0].BackendName.Should().Be("Alpha");
        }

        /// <summary>首选后端名匹配不区分大小写。</summary>
        [Fact]
        public async Task OpenAsync_PreferredBackend_MatchesCaseInsensitively()
        {
            var fixture = new Fixture(preferredBackend: "bEtA");

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Composer.Created[0].BackendName.Should().Be("Beta");
        }

        /// <summary>打开过程中被取消时原样上抛，且不回退到下一个后端。</summary>
        /// <remarks>
        /// 取消是调用方的意图，不是「这个后端不行」。若把取消当成失败继续回退，
        /// 用户按了停止却看到播放器还在挨个试后端。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_Cancelled_PropagatesWithoutFallback()
        {
            using var cts = new CancellationTokenSource();
            var fixture = new Fixture();
            fixture.Composer.Selector = demuxer => fixture.Player(
                BackendGrouping.NameOf(demuxer), new OperationCanceledException(cts.Token));

            await using var player = fixture.CreatePlayer();
            var act = () => player.OpenAsync(new TestMediaSource("a.mp4"), cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            fixture.Composer.Created.Should().ContainSingle();
            fixture.Composer.Created[0].IsDisposed.Should().BeTrue();
        }

        /// <summary>取消令牌原样传给每个后端，不会被替换成 default。</summary>
        [Fact]
        public async Task OpenAsync_PassesCallerTokenToBackend()
        {
            using var cts = new CancellationTokenSource();
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), cts.Token);

            fixture.Composer.Created[0].ObservedToken.Should().Be(cts.Token);
        }

        /// <summary>打开成功前设置的音量/静音/速率/模式，会在打开后补投给后端。</summary>
        /// <remarks>
        /// 消费方通常在 Create 之后立刻设置音量，那时还没有 active 后端。
        /// 若不补投，用户的初始音量会被静默忽略——第一次播放总是满音量。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_ReplaysLocalSettingsToOpenedBackend()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            player.Volume = 0.25f;
            player.IsMuted = true;
            player.PlaybackRate = 1.5f;
            player.Mode = ProcessingMode.Fastest;

            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            var inner = fixture.Composer.Created[0];
            inner.Volume.Should().Be(0.25f);
            inner.IsMuted.Should().BeTrue();
            inner.PlaybackRate.Should().Be(1.5f);
            inner.Mode.Should().Be(ProcessingMode.Fastest);
        }

        /// <summary>打开后设置音量会立刻转发给后端，不只记在包装层。</summary>
        [Fact]
        public async Task VolumeAfterOpen_ForwardsToBackend()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            player.Volume = 0.5f;

            fixture.Composer.Created[0].Volume.Should().Be(0.5f);
            player.Volume.Should().Be(0.5f);
        }

    /// <summary>未打开时读音量返回本地值，不抛也算得对。</summary>
    [Fact]
    public void VolumeBeforeOpen_ReadsLocalValue()
    {
        var fixture = new Fixture();

        using var player = fixture.CreatePlayer();
        player.Volume = 0.75f;

        player.Volume.Should().Be(0.75f);
    }

    /// <summary>非法倍速在包装层 setter 即被拒绝，不得暂存后到 Open 补投时才炸。</summary>
    /// <remarks>
    /// 若 setter 不校验，NaN/非正速率会被暂存，Open 成功后 ApplyLocalSettings 才在每个后端上
    /// 抛 ArgumentOutOfRangeException，被回退逻辑当成「后端打不开」逐个试完全后端，
    /// 最终误导性地抛 MediaBackendUnsupportedException。拒绝必须发生在设置当下。
    /// </remarks>
    [Fact]
    public void PlaybackRate_BeforeOpen_RejectsInvalidValues()
    {
        var fixture = new Fixture();
        using var player = fixture.CreatePlayer();

        foreach (var bad in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
        {
            Action act = () => { player.PlaybackRate = bad; };
            act.Should().Throw<ArgumentOutOfRangeException>();
        }
    }

    /// <summary>拒绝非法倍速后本地速率保持默认，Open 不受污染仍能正常打开。</summary>
    [Fact]
    public async Task PlaybackRate_RejectedInvalid_DoesNotPoisonOpen()
    {
        var fixture = new Fixture();
        await using var player = fixture.CreatePlayer();

        Action setBad = () => { player.PlaybackRate = 0f; };
        setBad.Should().Throw<ArgumentOutOfRangeException>();

        await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
        player.State.Should().Be(MediaState.Playing);
        player.PlaybackRate.Should().Be(1f);
    }

        /// <summary>未打开时调用 Play 抛异常——静默忽略会让调用方以为已经在播。</summary>
        [Fact]
        public async Task PlayAsync_BeforeOpen_Throws()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            var act = () => player.PlayAsync();

            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        /// <summary>未打开时调用 Seek 抛异常。</summary>
        [Fact]
        public async Task SeekAsync_BeforeOpen_Throws()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            var act = () => player.SeekAsync(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

            await act.Should().ThrowAsync<InvalidOperationException>();
        }

        /// <summary>未打开时 Pause 与 Stop 是空操作，不抛——停止未播放的东西是合法的。</summary>
        [Fact]
        public async Task PauseAndStopBeforeOpen_CompleteWithoutThrowing()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            await player.PauseAsync();
            await player.StopAsync(TestContext.Current.CancellationToken);
        }

        /// <summary>重新打开会先释放上一次的后端，避免新旧两份同时持有资源。</summary>
        [Fact]
        public async Task OpenAsync_Reopen_DisposesPreviousBackend()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            var first = fixture.Composer.Created[0];

            await player.OpenAsync(new TestMediaSource("b.mp4"), TestContext.Current.CancellationToken);

            first.IsDisposed.Should().BeTrue();
            fixture.Composer.Created[^1].IsDisposed.Should().BeFalse();
        }

        /// <summary>重新打开会先摘掉旧后端的全部事件，避免同一事件被转发两次。</summary>
        /// <remarks>
        /// 事件双发是包装层最典型的错误：旧后端仍被某个后台线程引用时会继续推事件，
        /// UI 就会看到上一部片的进度条在动。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_Reopen_DetachesPreviousEvents()
        {
            var fixture = new Fixture();
            var counts = 0;

            await using var player = fixture.CreatePlayer();
            player.StateChanged += (_, _) => counts++;

            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            var first = fixture.Composer.Created[0];
            first.RaiseStateChanged(MediaState.Playing, MediaState.Paused);
            counts.Should().Be(1);

            await player.OpenAsync(new TestMediaSource("b.mp4"), TestContext.Current.CancellationToken);
            first.RaiseStateChanged(MediaState.Paused, MediaState.Playing);

            counts.Should().Be(1);
        }

        /// <summary>后端事件统一以包装层自身为 sender 转发，不暴露易变的 inner。</summary>
        /// <remarks>
        /// 消费方手里持有的是包装层，收到 sender 是 inner 会诱导它们去比较或强转，
        /// 而后端恰恰是回退路径上会被换掉的那一层。
        /// </remarks>
        [Fact]
        public async Task Events_AreForwardedWithWrapperAsSender()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            object? requestedSender = null;
            player.StateChanged += (sender, _) => requestedSender = sender;

            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            fixture.Composer.Created[0].RaiseStateChanged(MediaState.Playing, MediaState.Paused);

            requestedSender.Should().BeSameAs(player);
        }

        /// <summary>StateChanged 订阅者异常被隔离：后续订阅者仍收到事件，异常不逃逸回后端引发点。</summary>
        /// <remarks>
        /// 转发运行在后端的事件引发点（自然 EOS 时是管线线程）；一个坏订阅者若能抛回引发点，
        /// 会令管线故障，且排在它后面的订阅者全部收不到状态变更。
        /// </remarks>
        [Fact]
        public async Task Events_StateChanged_ThrowingSubscriber_IsIsolated()
        {
            var fixture = new Fixture();
            MediaState? received = null;

            await using var player = fixture.CreatePlayer();
            player.StateChanged += (_, _) => throw new InvalidOperationException("订阅者故障");
            player.StateChanged += (_, e) => received = e.NewState;

            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            var act = () => fixture.Composer.Created[0].RaiseStateChanged(MediaState.Playing, MediaState.Ended);

            act.Should().NotThrow();
            received.Should().Be(MediaState.Ended);
        }

        /// <summary>位置、错误、字幕事件都逐类透传，不混用通道。</summary>
        [Fact]
        public async Task Events_ForwardEachChannelSeparately()
        {
            var fixture = new Fixture();
            TimeSpan? position = null;
            MediaErrorEventArgs? error = null;
            SubtitleFrame? subtitle = NewSubtitle();

            await using var player = fixture.CreatePlayer();
            player.PositionChanged += (_, p) => position = p;
            player.ErrorOccurred += (_, e) => error = e;
            player.SubtitleReceived += (_, s) => subtitle = s;

            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            var inner = fixture.Composer.Created[0];
            inner.RaisePositionChanged(TimeSpan.FromSeconds(7));
            inner.RaiseError(new MediaErrorEventArgs(MediaErrorCode.NetworkError, "断开"));
            inner.RaiseSubtitle(null);

            position.Should().Be(TimeSpan.FromSeconds(7));
            error!.ErrorCode.Should().Be(MediaErrorCode.NetworkError);
            subtitle.Should().BeNull();
        }

        /// <summary>文件源在打开前做一次格式探测，并把探测到的格式写进格式记忆。</summary>
        /// <remarks>
        /// 探测本身是可选的加速手段，但它决定格式记忆能否建立；
        /// 若探测结果被丢弃，同格式的第二个文件仍要走完整轮询。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_FileSource_ProbesAndRecordsFormatMemory()
        {
            var fixture = new Fixture();
            fixture.Detector.Profile = new MediaFormatProfile(ContainerFormat.MP4, VideoCodec.H265);

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            fixture.Detector.DetectCount.Should().Be(1);
            fixture.StreamFactory.Created.Should().ContainSingle();
            fixture.StreamFactory.Created[0].CloseCount.Should().Be(1);
        }

        /// <summary>网络源不做预探测——那会为一个还没开始播放的地址多建一次连接。</summary>
        [Fact]
        public async Task OpenAsync_NetworkSource_SkipsProbe()
        {
            var fixture = new Fixture();

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(
                new TestMediaSource("https://example.com/a.mp4", MediaSourceType.Network),
                TestContext.Current.CancellationToken);

            fixture.Detector.DetectCount.Should().Be(0);
            fixture.StreamFactory.CreateCount.Should().Be(0);
        }

        /// <summary>探测抛异常时退回全试回退，不阻断播放。</summary>
        /// <remarks>
        /// 探测只是优化。让它成为打开的前置条件，等于给所有格式猜错的容器加了一道门。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_ProbeThrows_FallsBackToFullAttempt()
        {
            var fixture = new Fixture();
            fixture.Detector.ThrowOnDetect = new IOException("头部读失败");

            await using var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);

            player.State.Should().Be(MediaState.Playing);
            fixture.Composer.Created.Should().ContainSingle();
        }

        /// <summary>探测阶段被取消要原样上抛，不能被当成「探测失败」吞掉。</summary>
        /// <remarks>
        /// 这两者后果完全不同：探测失败可以继续试后端，取消则必须立刻停手。
        /// </remarks>
        [Fact]
        public async Task OpenAsync_ProbeCancelled_Propagates()
        {
            using var cts = new CancellationTokenSource();
            var fixture = new Fixture();
            fixture.Detector.ThrowOnDetect = new OperationCanceledException(cts.Token);

            await using var player = fixture.CreatePlayer();
            var act = () => player.OpenAsync(new TestMediaSource("a.mp4"), cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
            fixture.Composer.ExplicitCreateCount.Should().Be(0);
        }

        /// <summary>Dispose 后再 Dispose 不重复释放，也不抛。</summary>
        [Fact]
        public async Task DisposeAsync_CalledTwice_IsIdempotent()
        {
            var fixture = new Fixture();

            var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            var inner = fixture.Composer.Created[0];

            await player.DisposeAsync();
            await player.DisposeAsync();

            inner.DisposeAsyncCount.Should().Be(1);
        }

        /// <summary>同步 Dispose 也能释放后端，供 finally / using 兜底使用。</summary>
        [Fact]
        public async Task Dispose_ReleasesBackend()
        {
            var fixture = new Fixture();

            var player = fixture.CreatePlayer();
            await player.OpenAsync(new TestMediaSource("a.mp4"), TestContext.Current.CancellationToken);
            var inner = fixture.Composer.Created[0];

            player.Dispose();

            inner.DisposeCount.Should().Be(1);
        }

        /// <summary>用例装配：把「注册两个后端 + 可控 composer + 探测器与流工厂」拼在一起。</summary>
        /// <remarks>
        /// 后端名固定为 Alpha、Beta，用例通过 <see cref="FakeComposerFactory"/> 的 selector
        /// 决定每组的成败，从而只在一处控制尝试轨迹。
        /// </remarks>
        private sealed class Fixture
        {
            public Fixture(bool registerBackends = true, string? preferredBackend = null)
            {
                Provider = new FakeServiceProvider();

                if (registerBackends)
                {
                    Provider.AddFactories<IMediaDemuxerFactory>(
                        new AlphaDemuxerFactory(),
                        new BetaDemuxerFactory());
                    Provider.AddFactories<IVideoDecoderFactory>(new VideoFakes.AlphaDecoderFactory());
                    Provider.AddFactories<IAudioDecoderFactory>(new AudioFakes.AlphaDecoderFactory());
                    Provider.AddFactories<ISubtitleDecoderFactory>();
                }
                else
                {
                    Provider.AddFactories<IMediaDemuxerFactory>();
                    Provider.AddFactories<IVideoDecoderFactory>();
                    Provider.AddFactories<IAudioDecoderFactory>();
                    Provider.AddFactories<ISubtitleDecoderFactory>();
                }

                Provider.AddKeyed(typeof(IMediaPlayerFactory), "composer", Composer);

                _factory = new Lazy<BackendFallbackMediaPlayerFactory>(
                    () => new BackendFallbackMediaPlayerFactory(
                        Provider, loggerFactory: null, StreamFactory, Detector, preferredBackend));
            }

            public FakeServiceProvider Provider { get; }

            /// <summary>默认每个后端都能打开；用例可改写以制造失败或取消。</summary>
            public FakeComposerFactory Composer { get; } = new()
            {
                Selector = demuxer => new FakeMediaPlayer(BackendGrouping.NameOf(demuxer)),
            };

            public FakeFormatDetector Detector { get; } = new();

            public FakeStreamFactory StreamFactory { get; } = new();

            /// <summary>整个 fixture 共用同一个工厂：回退记忆存放在工厂上，换新工厂等于清空记忆。</summary>
            public BackendFallbackMediaPlayerFactory CreateFactory() => _factory.Value;

            /// <summary>文件级回退记忆，键为源标识。</summary>
            public ConcurrentDictionary<string, int> Cache => CreateFactory().Cache;

            /// <summary>格式级回退记忆，键为 (容器, 视频编码)。</summary>
            public ConcurrentDictionary<FormatKey, int> FormatCache => CreateFactory().FormatCache;

            private readonly Lazy<BackendFallbackMediaPlayerFactory> _factory;

            public FallbackMediaPlayer CreatePlayer() => (FallbackMediaPlayer)CreateFactory().Create();

            public FakeMediaPlayer Player(string backendName, Exception? failure = null)
                => new(backendName) { OpenException = failure };
        }
    }
}
