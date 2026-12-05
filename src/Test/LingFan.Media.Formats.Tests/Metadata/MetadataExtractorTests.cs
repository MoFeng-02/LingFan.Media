using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats.Metadata;

namespace LingFan.Media.Formats.Tests.Metadata;

/// <summary>
/// <see cref="MetadataExtractor"/> 的字段归一：大小写不敏感取键、年份宽松解析、缺失字段留空。
/// </summary>
/// <remarks>
/// <para>元数据是「有则更好、没有也不影响播放」的面：任何字段缺失或形态怪异都不许抛异常，
/// 否则一个损坏的标签就能让整个文件打不开。因此本类用例全部断言「不抛且降级正确」。</para>
/// <para>年份解析刻意宽松（从任意字符串里取前 4 位连续数字），以兼容 "2024"、"2024-01-01"、
/// 带版权符号前缀的 "2024" 等各后端的不同写法；但取不出 4 位数字时必须留空而不是猜。</para>
/// </remarks>
public sealed class MetadataExtractorTests
{
    /// <summary>空轨道列表、无额外字段时只填容器与时长。</summary>
    [Fact]
    public void Extract_NoTracksAndNoFields_KeepsOnlyContainerAndDuration()
    {
        MediaMetadata metadata = MetadataExtractor.Extract(
            ContainerFormat.MP4, [], TimeSpan.FromSeconds(42));

        metadata.ContainerFormat.Should().Be(ContainerFormat.MP4);
        metadata.Duration.Should().Be(TimeSpan.FromSeconds(42));
        metadata.Title.Should().BeNull();
        metadata.Artist.Should().BeNull();
        metadata.Album.Should().BeNull();
        metadata.Year.Should().BeNull();
        metadata.Genre.Should().BeNull();
    }

    /// <summary>小写键应被取到。</summary>
    [Fact]
    public void Extract_LowercaseKeys_PopulatesFields()
    {
        var fields = new Dictionary<string, string>
        {
            ["title"] = "标题",
            ["artist"] = "艺术家",
            ["album"] = "专辑",
            ["genre"] = "流派",
        };

        MediaMetadata metadata = MetadataExtractor.Extract(
            ContainerFormat.MKV, [], TimeSpan.Zero, fields);

        metadata.Title.Should().Be("标题");
        metadata.Artist.Should().Be("艺术家");
        metadata.Album.Should().Be("专辑");
        metadata.Genre.Should().Be("流派");
    }

    /// <summary>大写键同样应被取到——后端输出的键大小写风格不统一。</summary>
    /// <param name="key">键名写法。</param>
    [Theory]
    [InlineData("TITLE")]
    [InlineData("Title")]
    [InlineData("tItLe")]
    public void Extract_MixedCaseKey_StillMatches(string key)
    {
        var fields = new Dictionary<string, string> { [key] = "值" };

        MetadataExtractor.Extract(ContainerFormat.MP4, [], TimeSpan.Zero, fields)
            .Title.Should().Be("值");
    }

    /// <summary>纯 4 位年份应被解析。</summary>
    [Fact]
    public void Extract_FourDigitYear_Parses()
    {
        var fields = new Dictionary<string, string> { ["year"] = "2024" };

        MetadataExtractor.Extract(ContainerFormat.MP4, [], TimeSpan.Zero, fields)
            .Year.Should().Be(2024);
    }

    /// <summary>带日期的年份字符串应取前 4 位数字。</summary>
    /// <param name="raw">原始年份串。</param>
    [Theory]
    [InlineData("2024-01-01")]
    [InlineData("2024/01/01")]
    [InlineData("©2024")]
    [InlineData("发行于 2024 年")]
    public void Extract_YearWithSurroundingText_ExtractsFirstFourDigits(string raw)
    {
        var fields = new Dictionary<string, string> { ["year"] = raw };

        MetadataExtractor.Extract(ContainerFormat.MP4, [], TimeSpan.Zero, fields)
            .Year.Should().Be(2024);
    }

    /// <summary>不足 4 位连续数字时不得猜出年份。</summary>
    /// <param name="raw">原始年份串。</param>
    [Theory]
    [InlineData("24")]
    [InlineData("2")]
    [InlineData("abc")]
    [InlineData("20-24")]
    [InlineData("")]
    public void Extract_YearWithoutFourConsecutiveDigits_LeavesNull(string raw)
    {
        var fields = new Dictionary<string, string> { ["year"] = raw };

        MetadataExtractor.Extract(ContainerFormat.MP4, [], TimeSpan.Zero, fields)
            .Year.Should().BeNull();
    }

    /// <summary>超过 4 位的连续数字只取前 4 位（不整体转换）。</summary>
    /// <remarks>这条固化的是「取前 4 位」而非「整串解析」：20240101 应得 2024 而不是溢出或 20240101。</remarks>
    [Fact]
    public void Extract_EightDigitNumber_TakesFirstFourOnly()
    {
        var fields = new Dictionary<string, string> { ["year"] = "20240101" };

        MetadataExtractor.Extract(ContainerFormat.MP4, [], TimeSpan.Zero, fields)
            .Year.Should().Be(2024);
    }

    /// <summary>超长数字串只取前 4 位，因此不可能溢出——9999999999 得 9999 而不是留空。</summary>
    /// <remarks>
    /// 解析只切前 4 个字符再转换，4 位十进制最大 9999，永远在 int 范围内。
    /// 本用例同时钉住「不做整串转换」——若实现改成整串 int.TryParse，这条会立刻变红。
    /// </remarks>
    [Fact]
    public void Extract_TenDigitNumber_TakesFirstFourOnly()
    {
        var fields = new Dictionary<string, string> { ["year"] = "9999999999" };

        MetadataExtractor.Extract(ContainerFormat.MP4, [], TimeSpan.Zero, fields)
            .Year.Should().Be(9999);
    }

    /// <summary>额外字段应原样挂在结果上，供下游按需读取。</summary>
    [Fact]
    public void Extract_ExtraFields_PassedThroughUnchanged()
    {
        var fields = new Dictionary<string, string>
        {
            ["title"] = "标题",
            ["comment"] = "自定义注释",
            ["encoder"] = "某编码器",
        };

        MediaMetadata metadata = MetadataExtractor.Extract(
            ContainerFormat.MP4, [], TimeSpan.Zero, fields);

        metadata.ExtraFields.Should().ContainKey("comment").WhoseValue.Should().Be("自定义注释");
        metadata.ExtraFields.Should().ContainKey("encoder").WhoseValue.Should().Be("某编码器");
    }

    /// <summary>extraFields 传 null 时用空字典兜底，且不得抛。</summary>
    [Fact]
    public void Extract_NullExtraFields_DoesNotThrow()
    {
        MediaMetadata metadata = MetadataExtractor.Extract(
            ContainerFormat.MP4, [], TimeSpan.Zero, null);

        metadata.ExtraFields.Should().BeEmpty();
    }

    /// <summary>tracks 传 null 时抛——这是调用方的编码错误，不是数据问题。</summary>
    /// <remarks>
    /// 与「字段缺失降级」相反：轨道列表是本方法的必需输入，传 null 属于误用，
    /// 必须当场暴露而不是静默当成空列表。
    /// </remarks>
    [Fact]
    public void Extract_NullTracks_Throws()
    {
        Action act = () => MetadataExtractor.Extract(ContainerFormat.MP4, null!, TimeSpan.Zero);

        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>时长与容器格式原样透传，不做任何换算。</summary>
    [Fact]
    public void Extract_DurationAndContainer_AreTransparent()
    {
        TimeSpan duration = TimeSpan.FromMilliseconds(1234.5678);

        MediaMetadata metadata = MetadataExtractor.Extract(
            ContainerFormat.WebM, [], duration);

        metadata.Duration.Should().Be(duration);
        metadata.ContainerFormat.Should().Be(ContainerFormat.WebM);
    }

    /// <summary>额外字段为大小写混合字典时仍能取到 title（字典查找与遍历两条路径都覆盖）。</summary>
    [Fact]
    public void Extract_FieldDictionaryWithMixedCaseKeys_FindsTitle()
    {
        var fields = new Dictionary<string, string>
        {
            ["Comment"] = "注释",
            ["TITLE"] = "标题",
            ["Artist"] = "艺术家",
        };

        MediaMetadata metadata = MetadataExtractor.Extract(
            ContainerFormat.MP4, [], TimeSpan.Zero, fields);

        metadata.Title.Should().Be("标题");
        metadata.Artist.Should().Be("艺术家");
    }
}
