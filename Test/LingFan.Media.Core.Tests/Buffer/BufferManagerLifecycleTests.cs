using System.Diagnostics;
using System.Threading.Channels;
using AwesomeAssertions;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="BufferManager"/> 的生命周期语义：停止能中断阻塞读、读故障必关队列并上报、
/// 流末后定位须显式重建通道。
/// </summary>
/// <remarks>
/// <para>这三件事都不会在正常路径上显形，但任一缺失的后果都是「播放器卡住且不报错」——
/// 停止不生效则旧读线程继续写已切换的队列；读故障不关队列则消费侧在空通道上永久等待；
/// 流末后不重建通道则定位写入直接抛异常，定位表现为无声失败。</para>
/// <para>用例用「替身阻塞在读到取消为止」制造可控的窗口，不依赖真实 I/O 时序。</para>
/// </remarks>
public sealed class BufferManagerLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static BufferManager Manager(FakeDemuxer demuxer) =>
        new(demuxer, NullLogger<BufferManager>.Instance);

    private static MediaPacket Packet(int trackIndex, int byteCount) =>
        new(trackIndex, new byte[byteCount], TimeSpan.Zero, TimeSpan.FromSeconds(0.2), true);

    /// <summary>停止会取消阻塞中的读，启动任务以取消收场（不是挂死）。</summary>
    [Fact]
    public async Task Stop_CancelsBlockedRead_AndStartAsyncEndsCanceled()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        manager.Stop();

        Func<Task> act = () => start;
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>停止后读取循环退出，不再向解封装器索取新包。</summary>
    [Fact]
    public async Task Stop_StopsTheReaderLoop()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        manager.Stop();
        try { await start; } catch (OperationCanceledException) { }

        int readsAfterStop = demuxer.ReadCount;
        await Task.Delay(100, Ct);
        demuxer.ReadCount.Should().Be(readsAfterStop);
    }

    /// <summary>停止是幂等的：已停止的缓冲管理器再次停止不抛异常。</summary>
    [Fact]
    public async Task Stop_CalledTwice_DoesNotThrow()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        manager.Stop();
        manager.Stop();

        try { await start; } catch (OperationCanceledException) { }
    }

    /// <summary>读故障：队列必须关闭（消费侧以 EOF 收场）、异常经事件上报、启动任务失败。</summary>
    [Fact]
    public async Task ReaderFault_ClosesQueuesAndRaisesEvent()
    {
        InvalidOperationException boom = new("解封装器读失败");
        FakeDemuxer demuxer = new FakeDemuxer { ThrowOnRead = boom };
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        List<Exception> faults = [];
        manager.ReaderFaulted += (_, ex) => faults.Add(ex);

        Func<Task> act = () => manager.StartAsync(Ct);
        await act.Should().ThrowAsync<InvalidOperationException>();

        faults.Should().ContainSingle().Which.Should().BeSameAs(boom);
        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1)).Should().BeFalse();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 1)).Should().BeFalse();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 1)).Should().BeFalse();
    }

    /// <summary>
    /// 故障通知先于启动任务失败完成：订阅者阻塞期间 StartAsync 不得已完成。
    /// </summary>
    /// <remarks>
    /// 用阻塞订阅者构造确定性窗口：若顺序颠倒（先置任务失败再发事件），任务会在订阅者
    /// 阻塞期间完成，宽限窗口内必然观察到；正确顺序下任务在订阅者返回前不可能完成。
    /// </remarks>
    [Fact]
    public async Task ReaderFault_EventPrecedesStartAsyncFailure()
    {
        FakeDemuxer demuxer = new FakeDemuxer { ThrowOnRead = new InvalidOperationException("读失败") };
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        using var handlerEntered = new ManualResetEventSlim(false);
        using var releaseHandler = new ManualResetEventSlim(false);
        manager.ReaderFaulted += (_, _) =>
        {
            handlerEntered.Set();
            releaseHandler.Wait();
        };

        Task start = manager.StartAsync(Ct);
        handlerEntered.Wait(Ct);

        // 给「顺序颠倒」的任务续体充分的运行窗口；正确顺序下任务此刻不可能完成。
        Stopwatch sw = Stopwatch.StartNew();
        while (!start.IsCompleted && sw.ElapsedMilliseconds < 200)
            await Task.Delay(10, Ct);
        start.IsCompleted.Should().BeFalse("ReaderFaulted 必须先于 StartAsync 失败完成");

        releaseHandler.Set();
        Func<Task> act = () => start;
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    /// <summary>读故障后状态不是「就绪」——就绪意味着可以开始播放，而此刻已无数据可放。</summary>
    [Fact]
    public async Task ReaderFault_LeavesManagerNotReady()
    {
        FakeDemuxer demuxer = new FakeDemuxer { ThrowOnRead = new IOException("磁盘断开") };
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        try { await manager.StartAsync(Ct); } catch (IOException) { }

        manager.IsReady.Should().BeFalse();
    }

    /// <summary>定位在通道仍可写时不重建：已缓冲的包必须留着，重建会把它们丢掉。</summary>
    [Fact]
    public async Task PrepareForSeek_WhileChannelsOpen_KeepsBufferedPackets()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        MediaPacket buffered = Packet(0, 10);
        manager.VideoPacketQueue.Writer.TryWrite(buffered).Should().BeTrue();

        manager.PrepareForSeek();
        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        manager.VideoPacketQueue.Reader.TryRead(out MediaPacket? packet).Should().BeTrue();
        packet.Should().BeSameAs(buffered);
        packet!.IsDisposed.Should().BeFalse();

        manager.Stop();
        try { await start; } catch (OperationCanceledException) { }
    }

    /// <summary>流末之后定位：不重建就写不进去（通道已关闭），重建后恢复可写。</summary>
    [Fact]
    public async Task PrepareForSeek_AfterStreamEnd_RebuildsQueuesAndRestoresWritability()
    {
        FakeDemuxer demuxer = new FakeDemuxer { BlockWhenExhausted = false };
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        await manager.StartAsync(Ct);
        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1)).Should().BeFalse();

        // 流末后再次启动：先显式声明「这次是定位」，通道才会被重建。
        demuxer.BlockWhenExhausted = true;
        manager.PrepareForSeek();
        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 1);

        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1)).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 1)).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 1)).Should().BeTrue();

        manager.Stop();
        try { await start; } catch (OperationCanceledException) { }
    }

    /// <summary>流末后不声明定位就重启：旧通道仍关闭，读循环写入即失败并上报故障。</summary>
    [Fact]
    public async Task StartAsync_AfterStreamEndWithoutPrepareForSeek_FaultsOnClosedChannel()
    {
        FakeDemuxer demuxer = new FakeDemuxer { BlockWhenExhausted = false };
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);

        await manager.StartAsync(Ct);

        // 脚本换成有包但通道已关闭：写不进去，故障必须显形而不是静默丢包。
        demuxer.Enqueue(Packet(0, 10));
        List<Exception> faults = [];
        manager.ReaderFaulted += (_, ex) => faults.Add(ex);

        Func<Task> act = () => manager.StartAsync(Ct);
        await act.Should().ThrowAsync<ChannelClosedException>();

        faults.Should().ContainSingle().Which.Should().BeOfType<ChannelClosedException>();
    }

    /// <summary>重建队列会释放旧通道里残留的包——原生引用计数不释放就是泄漏。</summary>
    [Fact]
    public void ResetQueues_DisposesLeftoverPacketsAndReopensChannels()
    {
        BufferManager manager = Manager(new FakeDemuxer());
        MediaPacket video = Packet(0, 10);
        MediaPacket audio = Packet(1, 10);
        MediaPacket subtitle = Packet(2, 10);
        manager.VideoPacketQueue.Writer.TryWrite(video).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(audio).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(subtitle).Should().BeTrue();
        manager.Complete();

        manager.ResetQueues();

        video.IsDisposed.Should().BeTrue();
        audio.IsDisposed.Should().BeTrue();
        subtitle.IsDisposed.Should().BeTrue();
        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1)).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 1)).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 1)).Should().BeTrue();
        manager.State.Should().Be(BufferState.Empty);
    }

    /// <summary>完成之后清空仍能释放残留包（完成只关写端，读端还能把剩下的读完）。</summary>
    [Fact]
    public void Clear_AfterComplete_StillDisposesRemainingPackets()
    {
        BufferManager manager = Manager(new FakeDemuxer());
        MediaPacket video = Packet(0, 10);
        manager.VideoPacketQueue.Writer.TryWrite(video).Should().BeTrue();
        manager.Complete();

        manager.Clear();

        video.IsDisposed.Should().BeTrue();
        manager.BufferedBytes.Should().Be(0);
    }

    /// <summary>通过接口调用时语义一致：接口不额外拦截。</summary>
    [Fact]
    public async Task InterfaceSurface_ForwardsToManager()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        IBufferManager manager = Manager(demuxer);
        ((BufferManager)manager).SetTrackIndices(0, 1);

        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        manager.TargetDuration = TimeSpan.FromSeconds(3);
        manager.TargetDuration.Should().Be(TimeSpan.FromSeconds(3));
        manager.State.Should().Be(BufferState.Buffering);

        manager.Stop();
        try { await start; } catch (OperationCanceledException) { }

        manager.Clear();
        manager.State.Should().Be(BufferState.Empty);
    }

    /// <summary>启动返回后，旧操作令牌不得切断仍在运行的读取循环。</summary>
    [Fact]
    public async Task StartAsync_OperationTokenCanceledAfterReady_KeepsSessionReaderAlive()
    {
        FakeDemuxer demuxer = new FakeDemuxer().Enqueue(Packet(0, 10));
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        manager.TargetDuration = TimeSpan.FromSeconds(0.5);
        using var operationCts = new CancellationTokenSource();

        await manager.StartAsync(operationCts.Token);
        operationCts.Cancel();
        await Task.Delay(100, Ct);

        manager.ReaderTask.Should().NotBeNull();
        manager.ReaderTask!.IsCompleted.Should().BeFalse();
        int reads = demuxer.ReadCount;
        manager.Stop();
        try { await manager.ReaderTask; } catch (OperationCanceledException) { }
        demuxer.ReadCount.Should().Be(reads);
    }

    /// <summary>启动等待取消会停止该轮读取，但不会把取消伪装成流末。</summary>
    [Fact]
    public async Task StartAsync_OperationTokenCanceledBeforeReady_CancelsWithoutClosingQueues()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        using var operationCts = new CancellationTokenSource();
        Task start = manager.StartAsync(operationCts.Token);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        operationCts.Cancel();
        Func<Task> act = () => start;
        await act.Should().ThrowAsync<OperationCanceledException>();

        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1)).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 1)).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 1)).Should().BeTrue();
        manager.Stop();
    }

    /// <summary>内部 Stop 只停止读取，不关闭仍可被下一轮使用的包通道。</summary>
    [Fact]
    public async Task Stop_DoesNotCloseOpenPacketQueues()
    {
        FakeDemuxer demuxer = new FakeDemuxer();
        BufferManager manager = Manager(demuxer);
        manager.SetTrackIndices(0, 1);
        Task start = manager.StartAsync(Ct);
        await WaitUntilAsync(() => demuxer.ReadCount > 0);

        manager.Stop();
        try { await start; } catch (OperationCanceledException) { }

        manager.VideoPacketQueue.Writer.TryWrite(Packet(0, 1)).Should().BeTrue();
        manager.AudioPacketQueue.Writer.TryWrite(Packet(1, 1)).Should().BeTrue();
        manager.SubtitlePacketQueue.TryEnqueue(Packet(2, 1)).Should().BeTrue();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
