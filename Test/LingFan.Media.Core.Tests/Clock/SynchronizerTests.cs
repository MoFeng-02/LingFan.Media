using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;
using NSubstitute;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="Synchronizer"/> 的同步决策边界：Present / Wait / Drop 三档的判据与优先级。
/// </summary>
/// <remarks>
/// <para>被测对象只做决策、不做 I/O，所以用替身注入时钟位置即可完整覆盖判定分支——
/// 这类「纯函数式决策」正是单元测试能给出真实信心的地方，不涉及上屏或喂帧时序。</para>
/// <para>边界值按闭区间断言：delta 恰好等于阈值时落在「放行」一侧，
/// 与生产实现中的严格不等号保持一致。</para>
/// </remarks>
public sealed class SynchronizerTests
{
    private static readonly TimeSpan Latency = TimeSpan.FromMilliseconds(1000.0 / 60.0);

    private static (Synchronizer Sync, IMediaClock Clock) CreateAt(TimeSpan clockPosition)
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(clockPosition);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        clock.SyncThreshold.Returns(TimeSpan.FromMilliseconds(50));
        return (new Synchronizer(clock), clock);
    }

    private static VideoFrame FrameAt(TimeSpan timestamp) =>
        new(2, 2, PixelFormat.YUV420P, null!, timestamp, TimeSpan.FromMilliseconds(33), true);

    /// <summary>帧时间与时钟一致时应立即呈现。</summary>
    [Fact]
    public void CheckVideoFrame_AlignedTimestamp_Presents()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10))).Should().Be(SyncAction.Present);
    }

    /// <summary>帧时间超前超过上屏延迟时应等待。</summary>
    [Fact]
    public void CheckVideoFrame_AheadBeyondLatency_Waits()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10) + Latency + TimeSpan.FromMilliseconds(10)))
            .Should().Be(SyncAction.Wait);
    }

    /// <summary>帧超前量恰等于上屏延迟时应放行（严格大于才等待）。</summary>
    [Fact]
    public void CheckVideoFrame_AheadExactlyLatency_Presents()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10) + Latency))
            .Should().Be(SyncAction.Present);
    }

    /// <summary>帧落后超过丢帧阈值时应丢弃。</summary>
    [Fact]
    public void CheckVideoFrame_BehindBeyondDropThreshold_Drops()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(250)))
            .Should().Be(SyncAction.Drop);
    }

    /// <summary>帧落后量恰等于丢帧阈值时应放行（严格小于才丢弃）。</summary>
    [Fact]
    public void CheckVideoFrame_BehindExactlyDropThreshold_Presents()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10) - TimeSpan.FromMilliseconds(200)))
            .Should().Be(SyncAction.Present);
    }

    /// <summary>最快模式（关闭实时同步）下所有帧都放行，不做 Wait / Drop 判定。</summary>
    [Fact]
    public void CheckVideoFrame_RealTimeSyncDisabled_AlwaysPresents()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));
        sync.RealTimeSync = false;

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(0))).Should().Be(SyncAction.Present);
        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(60))).Should().Be(SyncAction.Present);
    }

    /// <summary>上屏延迟应可注入，且负值被夹到零。</summary>
    [Fact]
    public void PresentationLatency_NegativeValue_ClampsToZero()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(0));

        sync.PresentationLatency = TimeSpan.FromMilliseconds(-50);

        sync.PresentationLatency.Should().Be(TimeSpan.Zero);
    }

    /// <summary>注入的上屏延迟直接决定等待边界。</summary>
    [Fact]
    public void PresentationLatency_DrivesWaitBoundary()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(10));
        sync.PresentationLatency = TimeSpan.FromMilliseconds(500);

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10.3))).Should().Be(SyncAction.Present);
        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(10.6))).Should().Be(SyncAction.Wait);
    }

    /// <summary>设置主时钟源后，决策应读取该源而非媒体时钟。</summary>
    [Fact]
    public void SetMasterClockProvider_OverridesMediaClock()
    {
        var (sync, clock) = CreateAt(TimeSpan.FromSeconds(0));
        sync.SetMasterClockProvider(() => TimeSpan.FromSeconds(20));

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(20))).Should().Be(SyncAction.Present);

        // 媒体时钟停在 0：若决策仍读它，同一帧会判为 Wait；这里确认它压根没被读取
        _ = clock.DidNotReceive().Position;
    }

    /// <summary>传 null 应恢复为媒体时钟驱动。</summary>
    [Fact]
    public void SetMasterClockProvider_Null_RestoresMediaClock()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(5));
        sync.SetMasterClockProvider(() => TimeSpan.FromSeconds(20));

        sync.SetMasterClockProvider(null);

        sync.CheckVideoFrame(FrameAt(TimeSpan.FromSeconds(5))).Should().Be(SyncAction.Present);
    }

    /// <summary>存在主时钟源时，音频帧提交不得再硬跳时钟（锯齿成因）。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_WithProvider_DoesNotSyncClock()
    {
        var (sync, clock) = CreateAt(TimeSpan.Zero);
        sync.SetMasterClockProvider(() => TimeSpan.Zero);
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        clock.DidNotReceive().SyncTo(Arg.Any<TimeSpan>());
    }

    /// <summary>无主时钟源时，音频帧提交应按「结束时间减输出延迟」同步时钟。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_WithoutProvider_SyncsClockToFrameEnd()
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(TimeSpan.Zero);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        var sync = new Synchronizer(clock, audioLatency: TimeSpan.FromMilliseconds(30));
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        // 结束时间 2.020s 减去 30ms 延迟
        clock.Received(1).SyncTo(TimeSpan.FromMilliseconds(1990));
    }

    /// <summary>倍速下输出延迟是设备在途的实时时长，折算成媒体时长须乘当前倍率。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_AtOtherSpeed_ScalesLatencyByRate()
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(TimeSpan.Zero);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        clock.Speed.Returns(0.75f);
        var sync = new Synchronizer(clock, audioLatency: TimeSpan.FromMilliseconds(100));
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        // 结束时间 2.020s 减去 100ms x 0.75 = 75ms
        clock.Received(1).SyncTo(TimeSpan.FromMilliseconds(1945));
    }

    /// <summary>倍率大于 1 时同样按倍率折算在途延迟。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_AboveUnitySpeed_ScalesLatencyByRate()
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(TimeSpan.Zero);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        clock.Speed.Returns(1.5f);
        var sync = new Synchronizer(clock, audioLatency: TimeSpan.FromMilliseconds(100));
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        // 结束时间 2.020s 减去 100ms x 1.5 = 150ms
        clock.Received(1).SyncTo(TimeSpan.FromMilliseconds(1870));
    }

    /// <summary>Seek 应把时钟定位到目标位置。</summary>
    [Fact]
    public void OnSeek_SeeksClock()
    {
        var (sync, clock) = CreateAt(TimeSpan.Zero);

        sync.OnSeek(TimeSpan.FromSeconds(15));

        clock.Received(1).SeekTo(TimeSpan.FromSeconds(15));
    }

    /// <summary>CurrentMasterTime 与决策内部使用的时间源必须一致（避免判据分裂）。</summary>
    [Fact]
    public void CurrentMasterTime_MatchesDecisionSource()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(3));
        sync.SetMasterClockProvider(() => TimeSpan.FromSeconds(8));

        sync.CurrentMasterTime.Should().Be(TimeSpan.FromSeconds(8));
    }

    /// <summary>无主时钟源时 CurrentMasterTime 等于媒体时钟位置。</summary>
    [Fact]
    public void CurrentMasterTime_WithoutProvider_ReadsMediaClock()
    {
        var (sync, _) = CreateAt(TimeSpan.FromSeconds(3));

        sync.CurrentMasterTime.Should().Be(TimeSpan.FromSeconds(3));
    }

    /// <summary>设置实时延迟源后，提交校准按源取值而非构造期固定延迟（收尾排空阶段在途量小于容量估算）。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_WithLatencyProvider_UsesLiveLatency()
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(TimeSpan.Zero);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        var sync = new Synchronizer(clock, audioLatency: TimeSpan.FromMilliseconds(500));
        sync.SetLatencyProvider(() => TimeSpan.FromMilliseconds(80));
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        // 结束时间 2.020s 减去实时在途 80ms（若仍用固定 500ms 会得 1.520s）
        clock.Received(1).SyncTo(TimeSpan.FromMilliseconds(1940));
    }

    /// <summary>实时延迟源返回负值（设备读数异常）时回落固定延迟，不得把时钟推前。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_NegativeLiveLatency_FallsBackToFixed()
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(TimeSpan.Zero);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        var sync = new Synchronizer(clock, audioLatency: TimeSpan.FromMilliseconds(30));
        sync.SetLatencyProvider(() => TimeSpan.FromMilliseconds(-5));
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        clock.Received(1).SyncTo(TimeSpan.FromMilliseconds(1990));
    }

    /// <summary>传 null 应恢复固定延迟口径。</summary>
    [Fact]
    public void SetLatencyProvider_Null_RestoresFixedLatency()
    {
        IMediaClock clock = Substitute.For<IMediaClock>();
        clock.Position.Returns(TimeSpan.Zero);
        clock.DropThreshold.Returns(TimeSpan.FromMilliseconds(200));
        var sync = new Synchronizer(clock, audioLatency: TimeSpan.FromMilliseconds(30));
        sync.SetLatencyProvider(() => TimeSpan.FromMilliseconds(80));
        sync.SetLatencyProvider(null);
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        clock.Received(1).SyncTo(TimeSpan.FromMilliseconds(1990));
    }

    /// <summary>真实播放游标模式下实时延迟源不参与校准（游标本身已是可闻位置，提交旁路）。</summary>
    [Fact]
    public void OnAudioFrameSubmitted_MasterProviderWinsOverLatencyProvider()
    {
        var (sync, clock) = CreateAt(TimeSpan.Zero);
        sync.SetMasterClockProvider(() => TimeSpan.Zero);
        sync.SetLatencyProvider(() => TimeSpan.FromMilliseconds(80));
        var frame = new AudioFrame(new byte[16], 48000, 2, SampleFormat.S16,
            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(20), 960);

        sync.OnAudioFrameSubmitted(frame);

        clock.DidNotReceive().SyncTo(Arg.Any<TimeSpan>());
    }
}
