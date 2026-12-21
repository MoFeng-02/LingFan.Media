using AwesomeAssertions;

namespace LingFan.Media.Outputs.Wasapi.Tests;

/// <summary>
/// 惰性初始化连续失败门闩契约：阈值内瞬时失败静默自愈，达阈值锁定故障经 Submit 异常通道上报，
/// 锁定后恒报同一故障（fail-closed）。
/// </summary>
public sealed class LazyInitFaultGateTests
{
    /// <summary>阈值内的失败返回 null（丢帧重试路径）。</summary>
    [Fact]
    public void RecordFailure_BelowThreshold_ReturnsNull()
    {
        var gate = new LazyInitFaultGate(maxConsecutiveFailures: 3);

        gate.RecordFailure(new InvalidOperationException("1")).Should().BeNull();
        gate.RecordFailure(new InvalidOperationException("2")).Should().BeNull();
        gate.Fault.Should().BeNull();
    }

    /// <summary>达到阈值返回本次异常并锁定。</summary>
    [Fact]
    public void RecordFailure_AtThreshold_ReturnsAndLatchesException()
    {
        var gate = new LazyInitFaultGate(maxConsecutiveFailures: 3);
        var third = new InvalidOperationException("3");

        gate.RecordFailure(new InvalidOperationException("1"));
        gate.RecordFailure(new InvalidOperationException("2"));
        gate.RecordFailure(third).Should().BeSameAs(third);
        gate.Fault.Should().BeSameAs(third);
    }

    /// <summary>锁定后恒报首次锁定的故障，不被后续异常替换。</summary>
    [Fact]
    public void RecordFailure_AfterLatch_ReturnsLatchedNotNew()
    {
        var gate = new LazyInitFaultGate(maxConsecutiveFailures: 1);
        var first = new InvalidOperationException("first");

        gate.RecordFailure(first).Should().BeSameAs(first);
        gate.RecordFailure(new InvalidOperationException("later")).Should().BeSameAs(first);
    }

    /// <summary>阈值前的成功清零连续计数（瞬时失败自愈后重新累计）。</summary>
    [Fact]
    public void RecordSuccess_BeforeThreshold_ResetsConsecutiveCount()
    {
        var gate = new LazyInitFaultGate(maxConsecutiveFailures: 3);

        gate.RecordFailure(new InvalidOperationException("1"));
        gate.RecordFailure(new InvalidOperationException("2"));
        gate.RecordSuccess();
        gate.RecordFailure(new InvalidOperationException("3")).Should().BeNull();
        gate.RecordFailure(new InvalidOperationException("4")).Should().BeNull();
        gate.Fault.Should().BeNull();
    }

    /// <summary>阈值必须大于等于 1。</summary>
    [Fact]
    public void Ctor_NonPositiveThreshold_Throws()
    {
        var act = () => new LazyInitFaultGate(maxConsecutiveFailures: 0);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
