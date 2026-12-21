using System.Net;
using System.Security;
using AwesomeAssertions;
using LingFan.Media.Sources.Security;

namespace LingFan.Media.Sources.Tests;

/// <summary>
/// <see cref="SsrfGuard"/> 的地址分类与字面量解析：私有段边界、编码形式（hex/十进制/八进制点分）、
/// IPv4-mapped 与 IPv6 保留段。
/// </summary>
/// <remarks>
/// SSRF 防护的失效方式是「该拒的没拒」，不会抛异常也不会报错，只会安静地把内网请求发出去。
/// 用例因此以地址为输入、以「是否拒绝」为唯一断言，并对每个网段取边界两侧。
/// 真实 DNS 解析与建连归探针，这里只测纯字符串/地址判定。
/// </remarks>
public sealed class SsrfGuardTests
{
    [Theory]
    [InlineData("10.0.0.1")]
    [InlineData("10.255.255.255")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.255")]
    [InlineData("169.254.1.1")]
    [InlineData("0.0.0.0")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.255")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    public void IsPrivateOrLoopbackOrReserved_PrivateOrReservedV4_ReturnsTrue(string address)
    {
        SsrfGuard.IsPrivateOrLoopbackOrReserved(IPAddress.Parse(address)).Should().BeTrue();
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.15.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")]
    [InlineData("100.128.0.1")]
    [InlineData("11.0.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("223.255.255.255")]
    public void IsPrivateOrLoopbackOrReserved_PublicV4_ReturnsFalse(string address)
    {
        SsrfGuard.IsPrivateOrLoopbackOrReserved(IPAddress.Parse(address)).Should().BeFalse();
    }

    [Theory]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd00::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::127.0.0.1")]
    public void IsPrivateOrLoopbackOrReserved_ReservedV6_ReturnsTrue(string address)
    {
        SsrfGuard.IsPrivateOrLoopbackOrReserved(IPAddress.Parse(address)).Should().BeTrue();
    }

    [Theory]
    [InlineData("2001:4860:4860::8888")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void IsPrivateOrLoopbackOrReserved_PublicV6_ReturnsFalse(string address)
    {
        SsrfGuard.IsPrivateOrLoopbackOrReserved(IPAddress.Parse(address)).Should().BeFalse();
    }

    /// <summary>空地址视为不可判定，按「非私有」返回（由调用方先做空校验）。</summary>
    [Fact]
    public void IsPrivateOrLoopbackOrReserved_Null_ReturnsFalse()
    {
        SsrfGuard.IsPrivateOrLoopbackOrReserved(null!).Should().BeFalse();
    }

    [Theory]
    [InlineData("0x7f000001", "127.0.0.1")]
    [InlineData("0x7F000001", "127.0.0.1")]
    [InlineData("2130706433", "127.0.0.1")]
    [InlineData("0177.0.0.1", "127.0.0.1")]
    [InlineData("012.0.0.1", "10.0.0.1")]
    public void TryParseIpLiteral_EncodedForm_ParsesToSameAddress(string host, string expected)
    {
        SsrfGuard.TryParseIpLiteral(host, out IPAddress? ip).Should().BeTrue();

        ip.Should().Be(IPAddress.Parse(expected));
    }

    /// <summary>标准点分十进制不是本方法的职责（IPAddress.TryParse 已覆盖），返回 false。</summary>
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("192.168.0.1")]
    [InlineData("example.com")]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParseIpLiteral_NotEncodedForm_ReturnsFalse(string host)
    {
        SsrfGuard.TryParseIpLiteral(host, out IPAddress? ip).Should().BeFalse();

        ip.Should().BeNull();
    }

    /// <summary>无点分的整数按十进制解释（前导零不转八进制），映射到 32 位地址的低位。</summary>
    [Theory]
    [InlineData("0177", "0.0.0.177")]
    [InlineData("127", "0.0.0.127")]
    public void TryParseIpLiteral_BareInteger_TreatsAsDecimal(string host, string expected)
    {
        SsrfGuard.TryParseIpLiteral(host, out IPAddress? ip).Should().BeTrue();

        ip.Should().Be(IPAddress.Parse(expected));
    }

    /// <summary>八进制点分必须是四段；段数不符不解析。</summary>
    [Theory]
    [InlineData("0177.0.1")]
    [InlineData("0177.0.0.0.1")]
    [InlineData("0177.0.0")]
    public void TryParseIpLiteral_WrongSegmentCount_ReturnsFalse(string host)
    {
        SsrfGuard.TryParseIpLiteral(host, out _).Should().BeFalse();
    }

    /// <summary>超出 IPv4 范围的数值不解析（不得回绕成别的地址）。</summary>
    [Theory]
    [InlineData("0x100000000")]
    [InlineData("4294967296")]
    [InlineData("0177.0.0.256")]
    public void TryParseIpLiteral_OutOfRange_ReturnsFalse(string host)
    {
        SsrfGuard.TryParseIpLiteral(host, out _).Should().BeFalse();
    }

    /// <summary>DNS 解析结果落在私有段且未允许时拒绝，消息指向解析到的地址。</summary>
    [Fact]
    public void Validate_PrivateResolvedIp_Throws()
    {
        var act = () => SsrfGuard.Validate("example.com", [IPAddress.Parse("10.0.0.1")], false);

        act.Should().Throw<SecurityException>().WithMessage("*10.0.0.1*");
    }

    /// <summary>允许内网时同一地址放行。</summary>
    [Fact]
    public void Validate_PrivateResolvedIpAllowed_DoesNotThrow()
    {
        var act = () => SsrfGuard.Validate("example.com", [IPAddress.Parse("10.0.0.1")], true);

        act.Should().NotThrow();
    }

    /// <summary>全部解析结果都是公网地址时放行。</summary>
    [Fact]
    public void Validate_PublicResolvedIps_DoesNotThrow()
    {
        var act = () => SsrfGuard.Validate("example.com",
            [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("1.1.1.1")], false);

        act.Should().NotThrow();
    }

    /// <summary>多地址中只要有一个私有就必须整体拒绝（防 DNS 轮询绕过）。</summary>
    [Fact]
    public void Validate_MixedResolvedIps_Throws()
    {
        var act = () => SsrfGuard.Validate("example.com",
            [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("192.168.0.1")], false);

        act.Should().Throw<SecurityException>();
    }

    /// <summary>主机名本身是编码形式的私有地址时也拒绝（解析结果为空也不放过）。</summary>
    [Theory]
    [InlineData("0x7f000001")]
    [InlineData("2130706433")]
    [InlineData("0177.0.0.1")]
    public void Validate_EncodedPrivateHostLiteral_Throws(string host)
    {
        var act = () => SsrfGuard.Validate(host, [], false);

        act.Should().Throw<SecurityException>().WithMessage("*SSRF*");
    }

    /// <summary>主机名为公网编码形式时放行。</summary>
    [Fact]
    public void Validate_EncodedPublicHostLiteral_DoesNotThrow()
    {
        var act = () => SsrfGuard.Validate("0x08080808", [], false);

        act.Should().NotThrow();
    }

    /// <summary>解析结果数组为 null 属于编程错误，显式抛出。</summary>
    [Fact]
    public void Validate_NullResolvedIps_Throws()
    {
        var act = () => SsrfGuard.Validate("example.com", null!, false);

        act.Should().Throw<ArgumentNullException>().WithParameterName("resolvedIps");
    }
}
