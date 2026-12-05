using AwesomeAssertions;
using LingFan.Media.Formats.MP4.Tracks;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="TrackHeaderParser"/> 对 tkhd 的解析：16.16 定点宽高取整数部分、
/// 变换矩阵只认四个直角形态、非直角一律归 0。
/// </summary>
/// <remarks>
/// 手机竖拍视频靠矩阵携带 90/270 度旋转；判错会让画面横躺或镜像，而解析本身不会报错。
/// 用例对四个直角形态逐一断言，并对缩放/斜切形态断言「归 0 而非猜测角度」。
/// </remarks>
public sealed class TrackHeaderParserTests
{
    private const int One = 0x00010000;

    /// <summary>按 tkhd 字段序构造载荷：矩阵 9 个 32 位分量，宽高为 16.16 定点。</summary>
    private static byte[] Payload(byte version, uint trackId, ulong duration,
        int width, int height, int a, int b, int c, int d)
    {
        var payload = new FullBoxPayload(version);
        payload.U64(0);                       // creation_time（v1）
        payload.U64(0);                       // modification_time（v1）
        payload.U32(trackId);
        payload.U32(0);                       // reserved
        payload.U64(duration);                // duration（v1）
        payload.U32(0);                       // reserved[0]
        payload.U32(0);                       // reserved[1]
        payload.Raw(0, 0, 0, 0, 0, 0, 0, 0);  // layer/alt_group/volume/reserved
        payload.I32(a);
        payload.I32(b);
        payload.I32(0);                       // matrix[2]
        payload.I32(c);
        payload.I32(d);
        payload.I32(0);                       // matrix[5]
        payload.I32(0);                       // matrix[6]
        payload.I32(0);                       // matrix[7]
        payload.I32(0x40000000);              // matrix[8]（2.30 的 1.0）
        payload.I32(width << 16);
        payload.I32(height << 16);
        return payload.ToArray();
    }

    /// <summary>version 1 载荷的前两个时间字段是 64 位，需补齐到与 v0 相同的偏移。</summary>
    private static byte[] PayloadV0(uint trackId, ulong duration,
        int width, int height, int a, int b, int c, int d)
    {
        var payload = new FullBoxPayload(0);
        payload.U32(0);                       // creation_time
        payload.U32(0);                       // modification_time
        payload.U32(trackId);
        payload.U32(0);                       // reserved
        payload.U32((uint)duration);
        payload.U32(0);                       // reserved[0]
        payload.U32(0);                       // reserved[1]
        payload.Raw(0, 0, 0, 0, 0, 0, 0, 0);
        payload.I32(a);
        payload.I32(b);
        payload.I32(0);
        payload.I32(c);
        payload.I32(d);
        payload.I32(0);
        payload.I32(0);
        payload.I32(0);
        payload.I32(0x40000000);
        payload.I32(width << 16);
        payload.I32(height << 16);
        return payload.ToArray();
    }

    [Fact]
    public void Parse_Version0_ReadsTrackIdAndDimensions()
    {
        byte[] payload = PayloadV0(3, 5000, 1920, 1080, One, 0, 0, One);

        TrackHeader header = TrackHeaderParser.Parse(payload);

        header.TrackId.Should().Be(3u);
        header.Duration.Should().Be(5000ul);
        header.Width.Should().Be(1920);
        header.Height.Should().Be(1080);
        header.RotationDegrees.Should().Be(0);
    }

    [Fact]
    public void Parse_Version1_ReadsSixtyFourBitDuration()
    {
        byte[] payload = Payload(1, 7, 0x1_0000_0000, 1280, 720, One, 0, 0, One);

        TrackHeader header = TrackHeaderParser.Parse(payload);

        header.TrackId.Should().Be(7u);
        header.Duration.Should().Be(0x1_0000_0000ul);
        header.Width.Should().Be(1280);
        header.Height.Should().Be(720);
    }

    /// <summary>16.16 定点的宽高只取整数部分，小数位不四舍五入。</summary>
    [Fact]
    public void Parse_FractionalDimensions_TruncatesToIntegerPart()
    {
        byte[] payload = PayloadV0(1, 100, 1920, 1080, One, 0, 0, One);
        // 把宽度改写成 1920.75（1920<<16 | 0xC000）
        int offset = payload.Length - 8;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(
            payload.AsSpan(offset), (1920 << 16) | 0xC000);

        TrackHeaderParser.Parse(payload).Width.Should().Be(1920);
    }

    [Theory]
    [InlineData(One, 0, 0, One, 0)]
    [InlineData(0, One, -One, 0, 90)]
    [InlineData(-One, 0, 0, -One, 180)]
    [InlineData(0, -One, One, 0, 270)]
    public void Parse_RotationMatrix_MapsFourRightAngles(int a, int b, int c, int d, int expected)
    {
        byte[] payload = PayloadV0(1, 100, 1920, 1080, a, b, c, d);

        TrackHeaderParser.Parse(payload).RotationDegrees.Should().Be(expected);
    }

    /// <summary>缩放或斜切形态不做一般矩阵分解，按无旋转处理而不是猜一个角度。</summary>
    [Theory]
    [InlineData(One / 2, 0, 0, One / 2)]      // 0.5 倍缩放
    [InlineData(One, One, 0, One)]            // 斜切
    [InlineData(0, 0, 0, 0)]                  // 全零矩阵（损坏）
    [InlineData(One, 0, 0, -One)]             // 镜像
    public void Parse_NonRightAngleMatrix_FallsBackToZero(int a, int b, int c, int d)
    {
        byte[] payload = PayloadV0(1, 100, 1920, 1080, a, b, c, d);

        TrackHeaderParser.Parse(payload).RotationDegrees.Should().Be(0);
    }

    [Fact]
    public void Parse_TruncatedPayload_Throws()
    {
        byte[] payload = new FullBoxPayload(0).U32(0).ToArray();

        var act = () => TrackHeaderParser.Parse(payload);

        act.Should().Throw<NotSupportedException>();
    }
}
