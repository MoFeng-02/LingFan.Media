using AwesomeAssertions;
using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.Formats.MP4.Tracks;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="StsdParser"/> 对 stsd 的解析：只消费首条目、视频条目按 VisualSampleEntry 布局读宽高、
/// 只提取 avcC/hvcC 作为解码器配置。
/// </summary>
/// <remarks>
/// 采样描述决定解码器如何初始化：宽高读错会让解码器按错误尺寸解码，配置字节漏提则解码器无法启动。
/// 尺寸声明越界必须显式拒绝而不是截断读取——截断会把后续 box 的字节当成宽高，错得无声无息。
/// </remarks>
public sealed class StsdParserTests
{
    /// <summary>构造一条 VisualSampleEntry 的条目体（78 字节固定头）。</summary>
    private static byte[] VisualEntryBody(ushort width, ushort height, params byte[][] childBoxes)
    {
        var body = new List<byte>();
        body.AddRange(new byte[6]);            // reserved[6]
        body.AddRange(new byte[] { 0, 1 });    // data_reference_index
        body.AddRange(new byte[2]);            // pre_defined
        body.AddRange(new byte[2]);            // reserved
        body.AddRange(new byte[12]);           // pre_defined[3]
        body.AddRange(BigEndian16(width));
        body.AddRange(BigEndian16(height));
        body.AddRange(BigEndian32(0x00480000)); // horizresolution 72dpi
        body.AddRange(BigEndian32(0x00480000)); // vertresolution
        body.AddRange(new byte[4]);            // reserved
        body.AddRange(BigEndian16(1));         // frame_count
        body.AddRange(new byte[32]);           // compressorname
        body.AddRange(BigEndian16(0x0018));    // depth
        body.AddRange(BigEndian16(0xFFFF));    // pre_defined = -1
        foreach (byte[] child in childBoxes)
            body.AddRange(child);
        return body.ToArray();
    }

    private static byte[] ChildBox(uint type, byte[] payload)
    {
        var box = new List<byte>();
        box.AddRange(BigEndian32((uint)(8 + payload.Length)));
        box.AddRange(BigEndian32(type));
        box.AddRange(payload);
        return box.ToArray();
    }

    private static byte[] BigEndian16(ushort value) => new[] { (byte)(value >> 8), (byte)value };

    private static byte[] BigEndian32(uint value) =>
        new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };

    /// <summary>按 stsd 结构拼装：FullBox 头 + entry_count + 首条目（size + format + 条目体）。</summary>
    private static byte[] StsdPayload(uint entryCount, uint format, byte[] body)
    {
        var payload = new List<byte>();
        payload.AddRange(new byte[] { 0, 0, 0, 0 });   // version + flags
        payload.AddRange(BigEndian32(entryCount));
        payload.AddRange(BigEndian32((uint)(8 + body.Length)));
        payload.AddRange(BigEndian32(format));
        payload.AddRange(body);
        return payload.ToArray();
    }

    [Fact]
    public void Parse_Avc1Entry_ReadsCodedDimensions()
    {
        var track = new TrackModel();
        byte[] payload = StsdPayload(1, BoxTypes.Avc1, VisualEntryBody(1920, 1080));

        StsdParser.Parse(payload, track);

        track.SampleEntryType.Should().Be(BoxTypes.Avc1);
        track.CodedWidth.Should().Be(1920);
        track.CodedHeight.Should().Be(1080);
    }

    [Theory]
    [InlineData(0x61766331u)] // avc1
    [InlineData(0x61766333u)] // avc3
    [InlineData(0x68657631u)] // hev1
    [InlineData(0x68766331u)] // hvc1
    public void Parse_AllVideoFormats_ReadVisualEntry(uint format)
    {
        var track = new TrackModel();
        byte[] payload = StsdPayload(1, format, VisualEntryBody(1280, 720));

        StsdParser.Parse(payload, track);

        track.SampleEntryType.Should().Be(format);
        track.CodedWidth.Should().Be(1280);
        track.CodedHeight.Should().Be(720);
    }

    /// <summary>非视频条目只记 FourCC，不解析内部布局，也不填宽高。</summary>
    [Fact]
    public void Parse_NonVideoEntry_RecordsTypeOnly()
    {
        var track = new TrackModel();
        uint mp4a = 0x6D703461;
        byte[] payload = StsdPayload(1, mp4a, new byte[28]);

        StsdParser.Parse(payload, track);

        track.SampleEntryType.Should().Be(mp4a);
        track.CodedWidth.Should().Be(0);
        track.CodedHeight.Should().Be(0);
        track.CodecConfiguration.Should().BeNull();
    }

    [Fact]
    public void Parse_AvcCChildBox_ExtractsCodecConfiguration()
    {
        var track = new TrackModel();
        byte[] avcC = { 1, 0x64, 0x00, 0x1F, 0xFF, 0xE1, 0x00, 0x04 };
        byte[] payload = StsdPayload(1, BoxTypes.Avc1,
            VisualEntryBody(640, 480, ChildBox(BoxTypes.AvcC, avcC)));

        StsdParser.Parse(payload, track);

        track.CodecConfiguration.Should().Equal(avcC);
    }

    [Fact]
    public void Parse_HvcCChildBox_ExtractsCodecConfiguration()
    {
        var track = new TrackModel();
        byte[] hvcC = { 1, 0x01, 0x60, 0x00, 0x00, 0x00, 0x90 };
        byte[] payload = StsdPayload(1, BoxTypes.Hev1,
            VisualEntryBody(3840, 2160, ChildBox(BoxTypes.HvcC, hvcC)));

        StsdParser.Parse(payload, track);

        track.CodecConfiguration.Should().Equal(hvcC);
        track.CodedWidth.Should().Be(3840);
        track.CodedHeight.Should().Be(2160);
    }

    /// <summary>未知子 box 被跳过，不影响后续 avcC 的提取。</summary>
    [Fact]
    public void Parse_UnknownChildBox_IsSkippedBeforeAvcC()
    {
        var track = new TrackModel();
        uint pasp = 0x70617370;
        byte[] avcC = { 1, 0x42, 0x00, 0x1E };
        byte[] payload = StsdPayload(1, BoxTypes.Avc1,
            VisualEntryBody(320, 240, ChildBox(pasp, new byte[8]), ChildBox(BoxTypes.AvcC, avcC)));

        StsdParser.Parse(payload, track);

        track.CodecConfiguration.Should().Equal(avcC);
    }

    /// <summary>子 box 尺寸声明越界必须拒绝，不得按声明长度强行读取。</summary>
    [Fact]
    public void Parse_ChildBoxSizeBeyondBody_Throws()
    {
        var track = new TrackModel();
        byte[] body = VisualEntryBody(320, 240, ChildBox(BoxTypes.AvcC, new byte[4]));
        // 把子 box 的 size 改大，使其越过条目体末尾
        int sizeOffset = body.Length - 12;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(
            body.AsSpan(sizeOffset), 999u);
        byte[] payload = StsdPayload(1, BoxTypes.Avc1, body);

        var act = () => StsdParser.Parse(payload, track);

        act.Should().Throw<NotSupportedException>().WithMessage("*子 box*");
    }

    [Fact]
    public void Parse_EmptyTable_Throws()
    {
        var track = new TrackModel();
        byte[] payload = StsdPayload(0, BoxTypes.Avc1, Array.Empty<byte>());

        var act = () => StsdParser.Parse(payload, track);

        act.Should().Throw<NotSupportedException>().WithMessage("*空表*");
    }

    /// <summary>多描述轨道必须显式拒绝，不能静默按第一条配置解码全部采样。</summary>
    [Fact]
    public void Parse_MultipleSampleDescriptions_Throws()
    {
        var track = new TrackModel();
        byte[] payload = StsdPayload(2, BoxTypes.Avc1, VisualEntryBody(1920, 1080));

        var act = () => StsdParser.Parse(payload, track);

        act.Should().Throw<NotSupportedException>().WithMessage("*仅支持单描述轨道*");
    }

    /// <summary>条目尺寸声明超出剩余字节时拒绝，避免把后续 box 误读成条目体。</summary>
    [Fact]
    public void Parse_EntrySizeBeyondPayload_Throws()
    {
        var track = new TrackModel();
        var payload = new List<byte>();
        payload.AddRange(new byte[] { 0, 0, 0, 0 });
        payload.AddRange(BigEndian32(1));       // entry_count
        payload.AddRange(BigEndian32(5000));    // 声明尺寸远大于实际
        payload.AddRange(BigEndian32(BoxTypes.Avc1));
        payload.AddRange(new byte[8]);

        var act = () => StsdParser.Parse(payload.ToArray(), track);

        act.Should().Throw<NotSupportedException>().WithMessage("*尺寸声明越界*");
    }

    [Fact]
    public void Parse_TruncatedHeader_Throws()
    {
        var track = new TrackModel();

        var act = () => StsdParser.Parse(new byte[] { 0, 0, 0, 0 }, track);

        act.Should().Throw<NotSupportedException>();
    }
}
