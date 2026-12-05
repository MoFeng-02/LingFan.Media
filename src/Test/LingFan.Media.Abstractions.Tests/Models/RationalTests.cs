using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="Rational"/> 的构造校验与数值语义：分母为零必须拒绝，相等性按分子分母原样比较。
/// </summary>
/// <remarks>
/// 分母为零的拒绝是契约的一部分：下游按 <c>pts * av_q2d(time_base)</c> 换算时间戳，
/// 静默接受零分母会让整条时间轴变成 0 或抛 <see cref="DivideByZeroException"/>。
/// </remarks>
public sealed class RationalTests
{
    /// <summary>分母为零时构造必须抛，且参数名指向 denominator。</summary>
    [Fact]
    public void Constructor_ZeroDenominator_Throws()
    {
        var act = () => new Rational(30, 0);

        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("denominator");
    }

    /// <summary>负数分母是合法输入（分子分母各自保号），不得拒绝。</summary>
    [Fact]
    public void Constructor_NegativeDenominator_KeepsSigns()
    {
        var r = new Rational(1, -2);

        r.Numerator.Should().Be(1);
        r.Denominator.Should().Be(-2);
        r.ToDouble().Should().Be(-0.5);
    }

    /// <summary>常见帧率 30000/1001 换算后应等于 29.97 附近（手算常量，不复述实现）。</summary>
    [Fact]
    public void ToDouble_NtscFrameRate_MatchesHandComputedValue()
    {
        var r = new Rational(30_000, 1001);

        r.ToDouble().Should().BeApproximately(29.970_029_97, 1e-8);
    }

    /// <summary>分子为零时值为 0，不触发除零。</summary>
    [Fact]
    public void ToDouble_ZeroNumerator_ReturnsZero()
    {
        new Rational(0, 30).ToDouble().Should().Be(0.0);
    }

    /// <summary>字符串形式固定为「分子/分母」，供日志与元数据回显。</summary>
    [Fact]
    public void ToString_ReturnsSlashSeparatedForm()
    {
        new Rational(16, 9).ToString().Should().Be("16/9");
    }

    /// <summary>分子分母同时不同但比例相同的两个值不相等——相等性按字段比较，不做约分。</summary>
    [Fact]
    public void Equality_DifferentTermsSameRatio_AreNotEqual()
    {
        var a = new Rational(16, 9);
        var b = new Rational(32, 18);

        (a == b).Should().BeFalse();
        a.Equals(b).Should().BeFalse();
        a.Should().NotBe(b);
    }

    /// <summary>字段相同的两个值相等，且哈希码一致（可作为字典键）。</summary>
    [Fact]
    public void Equality_SameTerms_AreEqualWithSameHash()
    {
        var a = new Rational(24, 1);
        var b = new Rational(24, 1);

        (a == b).Should().BeTrue();
        (a != b).Should().BeFalse();
        a.GetHashCode().Should().Be(b.GetHashCode());
    }
}
