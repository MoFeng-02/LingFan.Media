using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats.Detection;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.Tests.Detection;

/// <summary>
/// <see cref="FormatDetector.DetectProfile"/> 的视频编码标识串搜索：各容器下的编码串映射、
/// 容器不匹配时不搜、搜索不到退回 Unknown。
/// </summary>
/// <remarks>
/// <para>这条探测是纯 ASCII 子串搜索，本身不做语法解析。它的价值在于「同格式第二次打开时跳过
/// 异常驱动回退」，所以判错的代价是回退路径选错——比判不出更糟。因此用例成对覆盖：
/// 该认的要认，且容器与编码串错配时绝不认。</para>
/// <para>编码标识串的取值来自各容器规范的公开命名（MP4 的 sample entry 类型、Matroska 的
/// CodecID），不是从实现反推。</para>
/// </remarks>
public sealed class VideoCodecProbeTests
{
    /// <summary>构造 MP4 头（ftyp）+ 额外字节。</summary>
    /// <param name="extra">附加内容。</param>
    /// <returns>数据字节。</returns>
    private static byte[] Mp4(params byte[] extra)
        => [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', .. extra];

    /// <summary>构造 Matroska 头（EBML + DocType matroska）+ 额外字节。</summary>
    /// <param name="extra">附加内容。</param>
    /// <returns>数据字节。</returns>
    private static byte[] Mkv(params byte[] extra)
        => [0x1A, 0x45, 0xDF, 0xA3, 0x42, 0x82, 0x88, .. "matroska"u8, .. extra];

    /// <summary>把字符串转 ASCII 字节。</summary>
    /// <param name="value">字符串。</param>
    /// <returns>ASCII 字节。</returns>
    private static byte[] Ascii(string value) => System.Text.Encoding.ASCII.GetBytes(value);

    /// <summary>探测器实例（DetectProfile 是契约实现，非静态）。</summary>
    private static readonly FormatDetector Detector = new();

    /// <summary>MP4 内含 avc1 时判为 H264。</summary>
    /// <param name="marker">sample entry 类型串。</param>
    [Theory]
    [InlineData("avc1")]
    [InlineData("avc3")]
    public void DetectProfile_Mp4AvcMarker_ReturnsH264(string marker)
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Mp4(Ascii(marker))));

        profile.Container.Should().Be(ContainerFormat.MP4);
        profile.Video.Should().Be(VideoCodec.H264);
    }

    /// <summary>MP4 内含 hvc1/hev1 时判为 H265。</summary>
    /// <param name="marker">sample entry 类型串。</param>
    [Theory]
    [InlineData("hvc1")]
    [InlineData("hev1")]
    public void DetectProfile_Mp4HevcMarker_ReturnsH265(string marker)
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Mp4(Ascii(marker))));

        profile.Video.Should().Be(VideoCodec.H265);
    }

    /// <summary>MP4 内含 av01 时判为 AV1。</summary>
    [Fact]
    public void DetectProfile_Mp4Av1Marker_ReturnsAv1()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mp4(Ascii("av01"))))
            .Video.Should().Be(VideoCodec.AV1);
    }

    /// <summary>MP4 内含 vp09 时判为 VP9。</summary>
    [Fact]
    public void DetectProfile_Mp4Vp9Marker_ReturnsVp9()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mp4(Ascii("vp09"))))
            .Video.Should().Be(VideoCodec.VP9);
    }

    /// <summary>MP4 内含 mp4v 时判为 MPEG4。</summary>
    [Fact]
    public void DetectProfile_Mp4Mpeg4Marker_ReturnsMpeg4()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mp4(Ascii("mp4v"))))
            .Video.Should().Be(VideoCodec.MPEG4);
    }

    /// <summary>MP4 内无任何已知编码串时视频编码为 Unknown，但容器仍是 MP4。</summary>
    /// <remarks>容器与编码是两个独立结论：编码判不出不得连累容器结论。</remarks>
    [Fact]
    public void DetectProfile_Mp4WithoutCodecMarker_ReturnsUnknownVideoButKeepsContainer()
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Mp4(Ascii("free"))));

        profile.Container.Should().Be(ContainerFormat.MP4);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>H265 优先于 H264：同时出现 hvc1 与 avc1 时判 H265。</summary>
    /// <remarks>
    /// 固化「先判新编码」的顺序：容器里可能同时残留多份 sample entry（如封面图的 avc1 缩略图），
    /// 主轨编码判成 H265 比判成 H264 更可能正确。
    /// </remarks>
    [Fact]
    public void DetectProfile_Mp4BothHevcAndAvcMarkers_ReturnsH265()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mp4([.. Ascii("avc1"), .. Ascii("hvc1")])))
            .Video.Should().Be(VideoCodec.H265);
    }

    /// <summary>Matroska 内含 V_MPEG4/ISO/AVC 时判为 H264。</summary>
    [Fact]
    public void DetectProfile_MkvAvcCodecId_ReturnsH264()
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Mkv(Ascii("V_MPEG4/ISO/AVC"))));

        profile.Container.Should().Be(ContainerFormat.MKV);
        profile.Video.Should().Be(VideoCodec.H264);
    }

    /// <summary>Matroska 内含 V_MPEGH/ISO/HEVC 时判为 H265。</summary>
    [Fact]
    public void DetectProfile_MkvHevcCodecId_ReturnsH265()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mkv(Ascii("V_MPEGH/ISO/HEVC"))))
            .Video.Should().Be(VideoCodec.H265);
    }

    /// <summary>Matroska 内含 V_VP9 时判为 VP9。</summary>
    [Fact]
    public void DetectProfile_MkvVp9CodecId_ReturnsVp9()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mkv(Ascii("V_VP9"))))
            .Video.Should().Be(VideoCodec.VP9);
    }

    /// <summary>Matroska 内含 V_AV1 时判为 AV1。</summary>
    [Fact]
    public void DetectProfile_MkvAv1CodecId_ReturnsAv1()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mkv(Ascii("V_AV1"))))
            .Video.Should().Be(VideoCodec.AV1);
    }

    /// <summary>Matroska 内含 V_MPEG2V 时判为 MPEG2。</summary>
    [Fact]
    public void DetectProfile_MkvMpeg2CodecId_ReturnsMpeg2()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mkv(Ascii("V_MPEG2V"))))
            .Video.Should().Be(VideoCodec.MPEG2);
    }

    /// <summary>MP4 容器内出现 Matroska 的 CodecID 时不得判出编码——跨容器串不通用。</summary>
    /// <remarks>
    /// 这是对抗性错配：把 MKV 的 CodecID 塞进 MP4 头里。
    /// 若判据跨容器共用一张表，就会在这里误判；按容器分表则必然退回 Unknown。
    /// </remarks>
    [Fact]
    public void DetectProfile_MkvCodecIdInsideMp4_ReturnsUnknownVideo()
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Mp4(Ascii("V_MPEG4/ISO/AVC"))));

        profile.Container.Should().Be(ContainerFormat.MP4);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>Matroska 容器内出现 MP4 的 sample entry 类型时不得判出编码。</summary>
    [Fact]
    public void DetectProfile_Mp4MarkerInsideMkv_ReturnsUnknownVideo()
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Mkv(Ascii("avc1"))));

        profile.Container.Should().Be(ContainerFormat.MKV);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>容器判不出时视频编码一律 Unknown——没有容器就没有可查的编码表。</summary>
    [Fact]
    public void DetectProfile_UnknownContainer_ReturnsUnknownVideo()
    {
        MediaFormatProfile profile = Detector.DetectProfile(
            new MemoryMediaStream(Ascii("avc1")));

        profile.Container.Should().Be(ContainerFormat.Unknown);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>编码标识串被截断（只留 avc）时不得判出编码。</summary>
    [Fact]
    public void DetectProfile_TruncatedMarker_ReturnsUnknownVideo()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mp4(Ascii("avc"))))
            .Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>编码标识串大小写错写（AVC1）时不得判出编码——sample entry 类型是大小写敏感的 FourCC。</summary>
    [Fact]
    public void DetectProfile_UppercaseMarker_ReturnsUnknownVideo()
    {
        Detector.DetectProfile(new MemoryMediaStream(Mp4(Ascii("AVC1"))))
            .Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>FLV 首个 video tag 的 codecId 为 7 时判为 H264。</summary>
    /// <remarks>
    /// FLV 布局：9 字节文件头 + 4 字节 PreviousTagSize0，之后是 tag。
    /// 本用例按此布局手工排字节：tagType=9、dataSize=5、第 11 字节高 4 位放 codecId。
    /// </remarks>
    [Fact]
    public void DetectProfile_FlvVideoTagCodecIdSeven_ReturnsH264()
    {
        var data = new byte[9 + 4 + 11 + 5];
        data[0] = (byte)'F';
        data[1] = (byte)'L';
        data[2] = (byte)'V';
        int tag = 9 + 4;
        data[tag] = 9;
        data[tag + 1] = 0;
        data[tag + 2] = 0;
        data[tag + 3] = 5;
        data[tag + 11] = 0x70;

        Detector.DetectProfile(new MemoryMediaStream(data)).Video.Should().Be(VideoCodec.H264);
    }

    /// <summary>FLV 首个 video tag 的 codecId 为 12 时判为 H265。</summary>
    [Fact]
    public void DetectProfile_FlvVideoTagCodecIdTwelve_ReturnsH265()
    {
        var data = new byte[9 + 4 + 11 + 5];
        data[0] = (byte)'F';
        data[1] = (byte)'L';
        data[2] = (byte)'V';
        int tag = 9 + 4;
        data[tag] = 9;
        data[tag + 3] = 5;
        data[tag + 11] = 0xC0;

        Detector.DetectProfile(new MemoryMediaStream(data)).Video.Should().Be(VideoCodec.H265);
    }

    /// <summary>FLV 首个 video tag 的 codecId 为其它值（如 2 = Sorenson H.263）时退回 Unknown。</summary>
    [Fact]
    public void DetectProfile_FlvUnsupportedCodecId_ReturnsUnknownVideo()
    {
        var data = new byte[9 + 4 + 11 + 5];
        data[0] = (byte)'F';
        data[1] = (byte)'L';
        data[2] = (byte)'V';
        int tag = 9 + 4;
        data[tag] = 9;
        data[tag + 3] = 5;
        data[tag + 11] = 0x20;

        MediaFormatProfile profile = Detector.DetectProfile(new MemoryMediaStream(data));

        profile.Container.Should().Be(ContainerFormat.FLV);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }

    /// <summary>FLV 只有音频 tag（type=8）时视频编码 Unknown，且不得越界读 tag 内容。</summary>
    [Fact]
    public void DetectProfile_FlvOnlyAudioTag_ReturnsUnknownVideo()
    {
        var data = new byte[9 + 4 + 11 + 5];
        data[0] = (byte)'F';
        data[1] = (byte)'L';
        data[2] = (byte)'V';
        int tag = 9 + 4;
        data[tag] = 8;
        data[tag + 3] = 5;

        MediaFormatProfile profile = Detector.DetectProfile(new MemoryMediaStream(data));

        profile.Container.Should().Be(ContainerFormat.FLV);
        profile.Video.Should().Be(VideoCodec.Unknown);
    }
}
