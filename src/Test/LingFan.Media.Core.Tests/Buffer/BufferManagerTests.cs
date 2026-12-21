using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="BufferManager"/> 的缓冲判定与包分发语义：就绪阈值、统计口径、按轨分发、进度事件。
/// </summary>
/// <remarks>
/// <para>这一层的契约是「什么时候算缓冲够了」与「包去了哪条队列」——阈值算错会让播放提前开始、
/// 中途断音；分发错轨会让解码器收到别人的包，表现为花屏或爆音，但都不报错。</para>
/// <para>用例通过把目标时长调小来实现确定性：就绪阈值是目标时长的 40%，
/// 只要让「最后一包恰好跨过阈值」，就绪时刻就由脚本决定，不依赖调度时序。</para>
/// </remarks>
public sealed class BufferManagerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BufferManager Manager(FakeDemuxer demuxer) =>
        new(demuxer, NullLogger<BufferManager>.Instance);

    private static MediaPacket Packet(int trackIndex, int byteCount, double durationSeconds) =>
        new(trackIndex, new byte[byteCount], TimeSpan.Zero, TimeSpan.FromSeconds(durationSeconds), true);

    /// <summary>初始状态为「空」：未开始缓冲、未就绪、统计为零、目标时长 5 秒。</summary>
    [Fact]
    public void NewManager_StartsEmptyWithDefaultTarget()
    {
        BufferManager manager = Manager(new FakeDemuxer());

        manager.State.Should().Be(BufferState.Empty);
        manager.IsReady.Should().BeFalse();
        manager.BufferedDuration.Should().Be(TimeSpan.Zero);
        manager.BufferedBytes.Should().Be(0);
        manager.TargetDuration.Should().Be(TimeSpan.FromSeconds(5));
    }

    /// <summary>目标时长只改目标，不改状态与统计。</summary>
    [Fact]
    public void TargetDuration_Setter_LeavesStateAndStatsUntouched()
    {
        BufferManager manager = Manager(new FakeDemuxer());

        manager.TargetDuration = TimeSpan.FromSeconds(10);

        manager.TargetDuration.Should().Be(TimeSpan.FromSeconds(10));
        manager.State.Should().Be(BufferState.Empty);
        manager.BufferedDuration.Should().Be(TimeSpan.Zero);
    }

    /// <summary>就绪阈值是目标时长的 40%：跨过之前不就绪，跨过那一刻就绪。</summary>
    [Fact]
    public async Task StartAsync_BecomesReadyExactlyAtFortyPercentOfTarget()
    {
        // 目标 1 秒 → 阈值 400 毫秒；三包各 200 毫秒，第三包才跨过。
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0.2))
            .Enqueue(Packet(0, 10, 0.2))
            .Enqueue(Packet(0, 10, 0.2));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        // 必须取就绪那一刻的缓冲量：就绪后读循环继续读，事后再看已被后续包拉高，
        // 阈值算错也看不出来（区分能力会丢）。
        TimeSpan readyAt = TimeSpan.MinValue;
        manager.BufferProgressChanged += (_, e) =>
        {
            if (e.State == BufferState.Ready && readyAt == TimeSpan.MinValue)
                readyAt = e.BufferedDuration;
        };

        await manager.StartAsync(Ct);

        manager.IsReady.Should().BeTrue();
        manager.State.Should().Be(BufferState.Ready);
        readyAt.Should().Be(TimeSpan.FromSeconds(0.4));
    }

    /// <summary>收紧目标时长会让阈值随之收紧：同一组包在默认目标下不够，在调小后够。</summary>
    [Fact]
    public async Task TargetDuration_TightenedBelowBufferedSpan_MakesQueueReadySooner()
    {
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0.3))
            .Enqueue(Packet(0, 10, 0.3));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        // 目标 1.2 秒 → 阈值 480 毫秒；两包共 600 毫秒，第二包跨过。
        manager.TargetDuration = TimeSpan.FromSeconds(1.2);

        await manager.StartAsync(Ct);

        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.6));
        manager.IsReady.Should().BeTrue();
    }

    /// <summary>网络流模式把就绪阈值抬到 5 秒：默认目标下 2 秒即就绪，网络模式下要到 5 秒。</summary>
    [Fact]
    public async Task ConfigureForNetworkStream_RaisesReadyThresholdToFiveSeconds()
    {
        // 五包各 1 秒：默认阈值 2 秒会在第二包就绪，网络模式阈值 5 秒要到第五包。
        FakeDemuxer demuxer = new FakeDemuxer();
        for (int i = 0; i < 5; i++)
            demuxer.Enqueue(Packet(0, 10, 1.0));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.ConfigureForNetworkStream();

        manager.TargetDuration.Should().Be(TimeSpan.FromSeconds(30));

        // 就绪那一瞬的缓冲量才算数：就绪后读循环仍在继续读，事后读 BufferedDuration 会被后续包拉高。
        TimeSpan readyAt = TimeSpan.MinValue;
        manager.BufferProgressChanged += (_, e) =>
        {
            if (e.State == BufferState.Ready && readyAt == TimeSpan.MinValue)
                readyAt = e.BufferedDuration;
        };

        await manager.StartAsync(Ct);

        manager.IsReady.Should().BeTrue();
        // 默认阈值 2 秒会在第二包就绪；报 5 秒才证明阈值确实被抬到 5 秒。
        readyAt.Should().Be(TimeSpan.FromSeconds(5));
    }

    /// <summary>无时长信息时以「有字节」为准就绪，避免无 Duration 的容器永远等不满阈值。</summary>
    [Fact]
    public async Task StartAsync_WithoutAnyDuration_BecomesReadyOnFirstBytes()
    {
        FakeDemuxer demuxer = new FakeDemuxer().Enqueue(Packet(0, 64, 0));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        await manager.StartAsync(Ct);

        manager.IsReady.Should().BeTrue();
        manager.BufferedDuration.Should().Be(TimeSpan.Zero);
        manager.BufferedBytes.Should().Be(64);
    }

    /// <summary>缓冲时长只累加有正时长的包，字节数则逐包累加（含字幕包）。</summary>
    [Fact]
    public async Task BufferedStats_CountDurationOnlyWhenPositive_ButBytesAlways()
    {
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0))
            .Enqueue(Packet(0, 10, 0))
            .Enqueue(Packet(2, 20, 0.4));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        await manager.StartAsync(Ct);

        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.4));
        manager.BufferedBytes.Should().Be(40);
    }

    /// <summary>按轨道索引分发：视频进视频队列、音频进音频队列、其余进字幕队列。</summary>
    [Fact]
    public async Task StartAsync_DistributesPacketsByTrackIndex()
    {
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0.2))
            .Enqueue(Packet(1, 20, 0.2))
            .Enqueue(Packet(2, 30, 0.2));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        // 目标 1.5 秒 → 阈值 600 毫秒；三包各 200 毫秒，前两包跨不过阈值，
        // 第三包先入字幕队列再触发就绪，因此 await 返回时三类包都已分发完毕。
        manager.TargetDuration = TimeSpan.FromSeconds(1.5);

        await manager.StartAsync(Ct);

        manager.VideoPacketQueue.Reader.TryRead(out MediaPacket? video).Should().BeTrue();
        video!.Data.Length.Should().Be(10);
        manager.AudioPacketQueue.Reader.TryRead(out MediaPacket? audio).Should().BeTrue();
        audio!.Data.Length.Should().Be(20);
        manager.SubtitlePacketQueue.TryDequeue(out MediaPacket? subtitle).Should().BeTrue();
        subtitle!.Data.Length.Should().Be(30);
    }

    /// <summary>轨道索引改变后，同一 TrackIndex 的包改投另一条队列。</summary>
    [Fact]
    public async Task SetTrackIndices_SwappedIndices_RoutePacketsAccordingly()
    {
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0.2))
            .Enqueue(Packet(1, 20, 0.2));
        BufferManager manager = Manager(demuxer);
        // 交换：轨道 0 是音频、轨道 1 是视频。
        manager.SetTrackIndices(1, 0);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        await manager.StartAsync(Ct);

        manager.VideoPacketQueue.Reader.TryRead(out MediaPacket? video).Should().BeTrue();
        video!.Data.Length.Should().Be(20);
        manager.AudioPacketQueue.Reader.TryRead(out MediaPacket? audio).Should().BeTrue();
        audio!.Data.Length.Should().Be(10);
    }

    /// <summary>进度事件：开始缓冲时进度 0，就绪时的进度为已缓冲时长与目标时长之比。</summary>
    [Fact]
    public async Task BufferProgressChanged_ReportsBufferingThenReadyWithRatio()
    {
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0.2))
            .Enqueue(Packet(0, 10, 0.2));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        List<BufferProgressEventArgs> events = [];
        manager.BufferProgressChanged += (_, e) => events.Add(e);

        await manager.StartAsync(Ct);

        events.Should().HaveCount(2);
        events[0].State.Should().Be(BufferState.Buffering);
        events[0].Progress.Should().Be(0f);
        events[1].State.Should().Be(BufferState.Ready);
        events[1].Progress.Should().BeApproximately(0.4f, 1e-6f);
        events[1].BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.4));
        events[1].BufferedBytes.Should().Be(20);
    }

    /// <summary>进度上限为 1：已缓冲远超目标时不报大于 1 的比例。</summary>
    [Fact]
    public async Task BufferProgressChanged_ClampsProgressAtOne()
    {
        FakeDemuxer demuxer = new FakeDemuxer().Enqueue(Packet(0, 10, 10.0));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        List<float> progresses = [];
        manager.BufferProgressChanged += (_, e) => progresses.Add(e.Progress);

        await manager.StartAsync(Ct);

        progresses[^1].Should().Be(1f);
    }

    /// <summary>流结束（读回 null）时判定为就绪并关闭包队列，消费侧不会永久等待。</summary>
    [Fact]
    public async Task StartAsync_EndOfStream_MarksReadyAndClosesQueues()
    {
        FakeDemuxer demuxer = new FakeDemuxer { BlockWhenExhausted = false };
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        await manager.StartAsync(Ct);

        manager.State.Should().Be(BufferState.Ready);
        manager.IsReady.Should().BeTrue();
        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1, 0.1)).Should().BeFalse();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 1, 0.1)).Should().BeFalse();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 1, 0.1)).Should().BeFalse();
    }

    /// <summary>清空把三条队列里的包全部释放，统计归零并对外报「空」。</summary>
    [Fact]
    public void Clear_DisposesAllQueuedPacketsAndResetsStats()
    {
        BufferManager manager = Manager(new FakeDemuxer());
        MediaPacket video = Packet(0, 10, 0.5);
        MediaPacket audio = Packet(1, 10, 0.5);
        MediaPacket subtitle = Packet(2, 10, 0.5);
        manager.VideoPacketQueue.Writer.TryWrite(video).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(audio).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(subtitle).Should().BeTrue();

        List<BufferProgressEventArgs> events = [];
        manager.BufferProgressChanged += (_, e) => events.Add(e);

        manager.Clear();

        video.IsDisposed.Should().BeTrue();
        audio.IsDisposed.Should().BeTrue();
        subtitle.IsDisposed.Should().BeTrue();
        manager.VideoPacketQueue.Reader.TryRead(out _).Should().BeFalse();
        manager.State.Should().Be(BufferState.Empty);
        manager.IsReady.Should().BeFalse();
        manager.BufferedBytes.Should().Be(0);
        events.Should().ContainSingle();
        events[0].State.Should().Be(BufferState.Empty);
    }

    /// <summary>清空不关闭队列：清空是丢弃已缓冲的数据，不是宣布流结束。</summary>
    [Fact]
    public void Clear_KeepsQueuesWritable()
    {
        BufferManager manager = Manager(new FakeDemuxer());

        manager.Clear();

        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 10, 0.1)).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 10, 0.1)).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 10, 0.1)).Should().BeTrue();
    }

    /// <summary>缓冲统计是「当前在队量」：包被取走即扣减，取空归零，而不是只增不减的累计读入量。</summary>
    [Fact]
    public async Task BufferedStats_DecreaseWhenPacketsConsumed()
    {
        // 两包各 300 毫秒：阈值 400 毫秒恰在第二包就绪；脚本用尽后读循环停在阻塞读，无后续包干扰。
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(0, 10, 0.3))
            .Enqueue(Packet(0, 10, 0.3));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        await manager.StartAsync(Ct);
        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.6));
        manager.BufferedBytes.Should().Be(20);

        manager.VideoPacketQueue.Reader.TryRead(out _).Should().BeTrue();
        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.3));
        manager.BufferedBytes.Should().Be(10);

        manager.VideoPacketQueue.Reader.TryRead(out _).Should().BeTrue();
        manager.BufferedDuration.Should().Be(TimeSpan.Zero);
        manager.BufferedBytes.Should().Be(0);
    }

    /// <summary>字幕包取走同样扣减缓冲统计。</summary>
    [Fact]
    public async Task BufferedStats_SubtitleDequeueDecrements()
    {
        FakeDemuxer demuxer = new FakeDemuxer()
            .Enqueue(Packet(2, 30, 0.5))
            .Enqueue(Packet(0, 10, 0.5));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        await manager.StartAsync(Ct);
        manager.BufferedBytes.Should().Be(40);
        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(1.0));

        manager.SubtitlePacketQueue.TryDequeue(out _).Should().BeTrue();
        manager.BufferedBytes.Should().Be(10);
        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.5));
    }

    /// <summary>字幕队列满被丢弃的包不计入统计：统计只计实际入队的包，丢弃包必须被释放。</summary>
    [Fact]
    public async Task BufferedStats_DroppedSubtitlePackets_NotCounted()
    {
        // 字幕队列容量 100：前 100 包入队，其余丢弃释放；末尾视频包触发就绪。
        FakeDemuxer demuxer = new FakeDemuxer();
        for (int i = 0; i < 100; i++)
            demuxer.Enqueue(Packet(2, 10, 0));
        MediaPacket dropped1 = Packet(2, 10, 0);
        MediaPacket dropped2 = Packet(2, 10, 0);
        demuxer.Enqueue(dropped1).Enqueue(dropped2);
        demuxer.Enqueue(Packet(0, 10, 0.5));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(1);

        await manager.StartAsync(Ct);

        // 就绪判定会在首个字幕包走「有字节无时长」兜底提前返回，读线程仍在处理剩余脚本：
        // 等待终态（丢弃包均已释放且视频包已计入）再断言，不依赖读线程调度时序。
        // 统计若误计丢弃包（1030）或漏计视频包（1000），终态不收敛，超时判失败。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!(dropped1.IsDisposed && dropped2.IsDisposed && manager.BufferedBytes == 1010))
        {
            if (sw.ElapsedMilliseconds > 5000)
                throw new TimeoutException("缓冲统计未在 5s 内收敛到终态（1010 字节且丢弃包已释放）");
            await Task.Delay(10, Ct);
        }

        manager.BufferedBytes.Should().Be(1010); // 100 字幕包 + 1 视频包
        manager.BufferedDuration.Should().Be(TimeSpan.FromSeconds(0.5));
        dropped1.IsDisposed.Should().BeTrue();
        dropped2.IsDisposed.Should().BeTrue();
    }
}
