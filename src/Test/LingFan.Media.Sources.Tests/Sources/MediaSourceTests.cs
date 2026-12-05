using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Sources.Tests;

/// <summary>
/// 媒体源构造期的参数校验与派生属性：<see cref="NetworkMediaSource"/> 的五道安全闸、
/// <see cref="FileMediaSource"/> 的路径归一、<see cref="StreamMediaSource"/> 的所有权标记。
/// </summary>
/// <remarks>
/// 构造期校验是唯一能在请求发出前拦住危险目标的位置；一旦放过，后续只能靠 DNS 与建连层兜底。
/// 用例因此逐条断言异常类型与参数名，而不只断言「抛了异常」——参数名错会让调用方改错地方。
/// 真实建连与 DNS 归探针，这里不发起任何网络请求。
/// </remarks>
public sealed class MediaSourceTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NetworkMediaSource_EmptyUrl_Throws(string url)
    {
        var act = () => new NetworkMediaSource(url);

        act.Should().Throw<ArgumentException>().WithParameterName("url")
            .WithMessage("URL 不能为空。*");
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("/local/path.mp4")]
    [InlineData("example.com/video.mp4")]
    public void NetworkMediaSource_RelativeOrMalformed_Throws(string url)
    {
        var act = () => new NetworkMediaSource(url);

        act.Should().Throw<ArgumentException>().WithParameterName("url");
    }

    [Theory]
    [InlineData("file:///C:/video.mp4")]
    [InlineData("FILE:///tmp/video.mp4")]
    public void NetworkMediaSource_FileScheme_Throws(string url)
    {
        var act = () => new NetworkMediaSource(url);

        act.Should().Throw<ArgumentException>().WithParameterName("url")
            .WithMessage("*file://*FileMediaSource*");
    }

    [Theory]
    [InlineData("ftp://example.com/video.mp4")]
    [InlineData("rtsp://example.com/stream")]
    [InlineData("ws://example.com/stream")]
    public void NetworkMediaSource_UnsupportedScheme_Throws(string url)
    {
        var act = () => new NetworkMediaSource(url);

        act.Should().Throw<ArgumentException>().WithParameterName("url")
            .WithMessage("*仅支持 http/https*");
    }

    [Theory]
    [InlineData("http://localhost/video.mp4")]
    [InlineData("http://LOCALHOST/video.mp4")]
    [InlineData("http://127.0.0.1/video.mp4")]
    [InlineData("http://10.0.0.1/video.mp4")]
    [InlineData("http://192.168.1.1/video.mp4")]
    [InlineData("http://172.16.0.1/video.mp4")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://0x7f000001/video.mp4")]
    [InlineData("http://2130706433/video.mp4")]
    [InlineData("http://0177.0.0.1/video.mp4")]
    [InlineData("http://[::1]/video.mp4")]
    [InlineData("http://[fe80::1]/video.mp4")]
    public void NetworkMediaSource_PrivateTarget_Throws(string url)
    {
        var act = () => new NetworkMediaSource(url);

        act.Should().Throw<ArgumentException>().WithParameterName("url")
            .WithMessage("*已拒绝*");
    }

    [Theory]
    [InlineData("http://localhost/video.mp4")]
    [InlineData("http://10.0.0.1/video.mp4")]
    [InlineData("http://0x7f000001/video.mp4")]
    public void NetworkMediaSource_PrivateTargetAllowed_DoesNotThrow(string url)
    {
        var act = () => new NetworkMediaSource(url, allowPrivateAddresses: true);

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("https://example.com/video.mp4")]
    [InlineData("http://8.8.8.8/video.mp4")]
    public void NetworkMediaSource_PublicTarget_DoesNotThrow(string url)
    {
        var act = () => new NetworkMediaSource(url);

        act.Should().NotThrow();
    }

    /// <summary>未显式指定时超时为 30 秒 / 10 秒，元数据集合为空而非 null。</summary>
    [Fact]
    public void NetworkMediaSource_Defaults_MatchDocumentedPolicy()
    {
        var source = new NetworkMediaSource("https://example.com/video.mp4");

        source.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        source.ReadTimeout.Should().Be(TimeSpan.FromSeconds(10));
        source.Headers.Should().BeEmpty();
        source.ExtraFields.Should().BeEmpty();
        source.AllowInsecureHttps.Should().BeFalse();
        source.AllowPrivateAddresses.Should().BeFalse();
        source.Cookies.Should().BeNull();
        source.Type.Should().Be(MediaSourceType.Network);
        source.Identifier.Should().Be(source.Url);
    }

    /// <summary>显式传入的选项原样保留。</summary>
    [Fact]
    public void NetworkMediaSource_ExplicitOptions_ArePreserved()
    {
        var source = new NetworkMediaSource(
            "https://example.com/video.mp4",
            headers: new Dictionary<string, string> { ["X-Test"] = "1" },
            timeout: TimeSpan.FromSeconds(5),
            allowInsecureHttps: true,
            cookies: [new MediaCookie("k", "v")],
            name: "示例",
            contentType: "video/mp4",
            isLive: true,
            extraFields: new Dictionary<string, string> { ["k"] = "v" },
            allowPrivateAddresses: true,
            readTimeout: TimeSpan.FromSeconds(2));

        source.Timeout.Should().Be(TimeSpan.FromSeconds(5));
        source.ReadTimeout.Should().Be(TimeSpan.FromSeconds(2));
        source.Headers.Should().ContainKey("X-Test");
        source.AllowInsecureHttps.Should().BeTrue();
        source.Cookies.Should().HaveCount(1);
        source.Name.Should().Be("示例");
        source.ContentType.Should().Be("video/mp4");
        source.IsLive.Should().BeTrue();
        source.ExtraFields.Should().ContainKey("k");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void FileMediaSource_EmptyPath_Throws(string path)
    {
        var act = () => new FileMediaSource(path);

        act.Should().Throw<ArgumentException>().WithParameterName("path")
            .WithMessage("文件路径不能为空。*");
    }

    /// <summary>相对路径在构造期即归一为绝对路径，避免工作目录变化后指向别处。</summary>
    [Fact]
    public void FileMediaSource_RelativePath_IsMadeAbsolute()
    {
        var source = new FileMediaSource("video.mp4");

        System.IO.Path.IsPathRooted(source.Path).Should().BeTrue();
        source.Path.Should().EndWith("video.mp4");
        source.Identifier.Should().Be(source.Path);
        source.IsLive.Should().BeFalse();
        source.Type.Should().Be(MediaSourceType.File);
    }

    /// <summary>未给名称时从路径取文件名。</summary>
    [Fact]
    public void FileMediaSource_WithoutName_DerivesFromPath()
    {
        var source = new FileMediaSource("/tmp/clips/demo.mkv");

        source.Name.Should().Be("demo.mkv");
    }

    /// <summary>显式名称优先于派生名。</summary>
    [Fact]
    public void FileMediaSource_ExplicitName_Wins()
    {
        new FileMediaSource("/tmp/demo.mkv", name: "自定义").Name.Should().Be("自定义");
    }

    [Fact]
    public void StreamMediaSource_NullStream_Throws()
    {
        var act = () => new StreamMediaSource(null!, "stream-1");

        act.Should().Throw<ArgumentNullException>().WithParameterName("stream");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void StreamMediaSource_EmptyIdentifier_Throws(string identifier)
    {
        var act = () => new StreamMediaSource(new MemoryStream(), identifier);

        act.Should().Throw<ArgumentException>().WithParameterName("identifier")
            .WithMessage("流标识符不能为空。*");
    }

    /// <summary>默认不接管底层流的生命周期。</summary>
    [Fact]
    public void StreamMediaSource_Defaults_DoNotOwnStream()
    {
        var stream = new MemoryStream();

        var source = new StreamMediaSource(stream, "stream-1");

        source.OwnsStream.Should().BeFalse();
        source.Stream.Should().BeSameAs(stream);
        source.IsLive.Should().BeFalse();
        source.ExtraFields.Should().BeEmpty();
        source.Type.Should().Be(MediaSourceType.Stream);
        source.Identifier.Should().Be("stream-1");
    }

    /// <summary>显式要求接管时标记保留，供上层在关闭时释放。</summary>
    [Fact]
    public void StreamMediaSource_ExplicitOptions_ArePreserved()
    {
        var stream = new MemoryStream();

        var source = new StreamMediaSource(stream, "stream-1", ownsStream: true,
            name: "摄像头", contentType: "video/h264", isLive: true,
            extraFields: new Dictionary<string, string> { ["k"] = "v" });

        source.OwnsStream.Should().BeTrue();
        source.Name.Should().Be("摄像头");
        source.ContentType.Should().Be("video/h264");
        source.IsLive.Should().BeTrue();
        source.ExtraFields.Should().ContainKey("k");
    }
}
