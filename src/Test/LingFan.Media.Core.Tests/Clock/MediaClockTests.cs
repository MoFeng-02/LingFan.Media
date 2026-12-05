using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Core;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="MediaClock"/> 的时钟语义：运行态推进、暂停冻结、定位、速度换算与同步跳变。
/// </summary>
/// <remarks>
/// <para>运行态位置由 <see cref="System.Diagnostics.Stopwatch"/> 驱动，绝对精度不可断言；
/// 因此用例只断言「确定性可判」的部分：停止态恒等、暂停后不再推进、单调性、
/// 以及跳变后落点与主时钟的等价关系。</para>
/// <para>把「墙上时间推进多少」写成断言会让用例在负载抖动时随机失败，
/// 这类时序精度只在探针的真实设备链路上才有意义。</para>
/// </remarks>
public sealed class MediaClockTests
{
    /// <summary>初始状态为停止且位置为零。</summary>
    [Fact]
    public void NewClock_IsStoppedAtZero()
    {
        var clock = new MediaClock();

        clock.IsRunning.Should().BeFalse();
        clock.Position.Should().Be(TimeSpan.Zero);
        clock.Speed.Should().Be(1.0f);
        clock.SyncSource.Should().Be(ClockSyncSource.Audio);
    }

    /// <summary>默认阈值应为本仓约定的 50ms / 200ms。</summary>
    [Fact]
    public void NewClock_HasDocumentedThresholds()
    {
        var clock = new MediaClock();

        clock.SyncThreshold.Should().Be(TimeSpan.FromMilliseconds(50));
        clock.DropThreshold.Should().Be(TimeSpan.FromMilliseconds(200));
    }

    /// <summary>停止态下位置恒等于基准位置，不随墙钟推进。</summary>
    [Fact]
    public void Position_WhenStopped_DoesNotAdvance()
    {
        var clock = new MediaClock();
        clock.SeekTo(TimeSpan.FromSeconds(5));

        TimeSpan first = clock.Position;
        Thread.Sleep(20);
        TimeSpan second = clock.Position;

        first.Should().Be(TimeSpan.FromSeconds(5));
        second.Should().Be(first);
    }

    /// <summary>启动后位置应单调不减。</summary>
    [Fact]
    public void Position_WhenRunning_IsMonotonic()
    {
        var clock = new MediaClock();
        clock.Start();

        TimeSpan a = clock.Position;
        Thread.Sleep(15);
        TimeSpan b = clock.Position;

        b.Should().BeGreaterThanOrEqualTo(a);
        clock.IsRunning.Should().BeTrue();
    }

    /// <summary>暂停应冻结当前位置，且后续读取不再变化。</summary>
    [Fact]
    public void Pause_FreezesPosition()
    {
        var clock = new MediaClock();
        clock.Start();
        Thread.Sleep(15);

        clock.Pause();
        TimeSpan frozen = clock.Position;
        Thread.Sleep(15);

        clock.Position.Should().Be(frozen);
        clock.IsRunning.Should().BeFalse();
    }

    /// <summary>重复 Start / Pause 应为幂等，不改变已冻结的位置。</summary>
    [Fact]
    public void StartAndPause_AreIdempotent()
    {
        var clock = new MediaClock();
        clock.Start();
        clock.Start();
        clock.Pause();
        TimeSpan frozen = clock.Position;

        clock.Pause();

        clock.Position.Should().Be(frozen);
    }

    /// <summary>Reset 应回到零并停止。</summary>
    [Fact]
    public void Reset_ReturnsToZeroAndStops()
    {
        var clock = new MediaClock();
        clock.Start();
        Thread.Sleep(10);

        clock.Reset();

        clock.Position.Should().Be(TimeSpan.Zero);
        clock.IsRunning.Should().BeFalse();
    }

    /// <summary>停止态 SeekTo 应直接落到目标位置。</summary>
    [Fact]
    public void SeekTo_WhenStopped_SetsPosition()
    {
        var clock = new MediaClock();

        clock.SeekTo(TimeSpan.FromSeconds(42));

        clock.Position.Should().Be(TimeSpan.FromSeconds(42));
    }

    /// <summary>运行态 SeekTo 后位置应从目标位置继续推进，而不是从零重新计时。</summary>
    [Fact]
    public void SeekTo_WhenRunning_ContinuesFromTarget()
    {
        var clock = new MediaClock();
        clock.Start();
        clock.SeekTo(TimeSpan.FromSeconds(100));

        TimeSpan position = clock.Position;

        position.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(100));
        position.Should().BeLessThan(TimeSpan.FromSeconds(101));
    }

    /// <summary>停止态 SyncTo 为硬赋值，位置等于主时钟位置。</summary>
    [Fact]
    public void SyncTo_WhenStopped_AssignsMasterPosition()
    {
        var clock = new MediaClock();

        clock.SyncTo(TimeSpan.FromSeconds(7));

        clock.Position.Should().Be(TimeSpan.FromSeconds(7));
    }

    /// <summary>运行态 SyncTo 后位置应落在主时钟位置附近（硬跳语义，误差远小于一帧）。</summary>
    [Fact]
    public void SyncTo_WhenRunning_AlignsToMaster()
    {
        var clock = new MediaClock();
        clock.Start();

        clock.SyncTo(TimeSpan.FromSeconds(30));

        TimeSpan drift = clock.Position - TimeSpan.FromSeconds(30);
        Math.Abs(drift.TotalMilliseconds).Should().BeLessThan(100);
    }

    /// <summary>速度写入后应可读回，且相同值写入不改变位置。</summary>
    [Fact]
    public void Speed_SetAndRead_KeepsPosition()
    {
        var clock = new MediaClock();
        clock.SeekTo(TimeSpan.FromSeconds(3));

        clock.Speed = 2.0f;

        clock.Speed.Should().Be(2.0f);
        clock.Position.Should().Be(TimeSpan.FromSeconds(3));
    }

    /// <summary>运行态改速度时应先把已推进的量结算进基准位置，避免位置回退。</summary>
    [Fact]
    public void Speed_ChangedWhileRunning_DoesNotRewindPosition()
    {
        var clock = new MediaClock();
        clock.Start();
        Thread.Sleep(20);
        TimeSpan before = clock.Position;

        clock.Speed = 0.5f;

        clock.Position.Should().BeGreaterThanOrEqualTo(before);
    }

    /// <summary>同步源与阈值应可写可读（供管线按设备能力调整）。</summary>
    [Fact]
    public void ThresholdsAndSyncSource_AreWritable()
    {
        var clock = new MediaClock();

        clock.SyncSource = ClockSyncSource.System;
        clock.SyncThreshold = TimeSpan.FromMilliseconds(30);
        clock.DropThreshold = TimeSpan.FromMilliseconds(120);

        clock.SyncSource.Should().Be(ClockSyncSource.System);
        clock.SyncThreshold.Should().Be(TimeSpan.FromMilliseconds(30));
        clock.DropThreshold.Should().Be(TimeSpan.FromMilliseconds(120));
    }
}
