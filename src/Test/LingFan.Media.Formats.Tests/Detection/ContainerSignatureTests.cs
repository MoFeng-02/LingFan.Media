using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats.Detection;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.Tests.Detection;

/// <summary>
/// <see cref="FormatDetector"/> 的容器魔数签名匹配：命中形态、最小长度、签名互不串味。
/// </summary>
/// <remarks>
/// <para>期望值来自各容器的公开格式规范（MP4 的 ftyp 位于文件第 5 字节起、RIFF 容器的
/// 类型字段位于第 9 字节起、FLV 与 EBML 的魔数位于第 1 字节起），不是从实现反推。</para>
/// <para>签名匹配是「要么认出、要么交回退」的二值判定：认错会让解封装器按错误容器打开文件，
/// 而认不出的代价只是走一次回退。因此用例的重点是「不该认的绝不许认」。</para>
/// </remarks>
public sealed class ContainerSignatureTests
{
    /// <summary>ftyp 位于第 5 字节起时应识别为 MP4。</summary>
    [Fact]
    public void Detect_FtypAtFourthByte_ReturnsMp4()
    {
        byte[] data = [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 0];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MP4);
    }

    /// <summary>ftyp 位于第 1 字节起（错位）时不得识别为 MP4——该偏移是 MP4 的 size 字段。</summary>
    [Fact]
    public void Detect_FtypAtFirstByte_ReturnsUnknown()
    {
        byte[] data = [(byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 0];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>恰好 8 字节（ftyp 签名的最短可判长度）应识别为 MP4。</summary>
    [Fact]
    public void Detect_ExactlyEightBytes_ReturnsMp4()
    {
        byte[] data = [0, 0, 0, 0, (byte)'f', (byte)'t', (byte)'y', (byte)'p'];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MP4);
    }

    /// <summary>不足 8 字节时即便前缀含 ftyp 也不得判为 MP4——读不完整就不猜。</summary>
    [Fact]
    public void Detect_SevenBytesWithFtypPrefix_ReturnsUnknown()
    {
        byte[] data = [0, 0, 0, 0, (byte)'f', (byte)'t', (byte)'y'];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>RIFF + AVI 类型字段应识别为 AVI。</summary>
    [Fact]
    public void Detect_RiffWithAviType_ReturnsAvi()
    {
        byte[] data =
        [
            (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0,
            (byte)'A', (byte)'V', (byte)'I', (byte)' ', 0, 0, 0, 0,
        ];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.AVI);
    }

    /// <summary>RIFF 但类型字段不是 AVI（如 WAVE）时不得判为 AVI。</summary>
    [Fact]
    public void Detect_RiffWithWaveType_ReturnsUnknown()
    {
        byte[] data =
        [
            (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0,
            (byte)'W', (byte)'A', (byte)'V', (byte)'E', 0, 0, 0, 0,
        ];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>RIFF 头完整但文件在第 12 字节前结束，不得越界判为 AVI。</summary>
    [Fact]
    public void Detect_RiffTruncatedBeforeType_ReturnsUnknown()
    {
        byte[] data = [(byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'A', (byte)'V', (byte)'I'];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>FLV 魔数位于第 1 字节起时应识别为 FLV。</summary>
    [Fact]
    public void Detect_FlvMagic_ReturnsFlv()
    {
        byte[] data = [(byte)'F', (byte)'L', (byte)'V', 0x01, 0x05, 0, 0, 0, 9];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.FLV);
    }

    /// <summary>EBML 魔数应进入 DocType 分支（缺 DocType 时按 Matroska 兜底）。</summary>
    [Fact]
    public void Detect_EbmlMagicWithoutDocType_ReturnsMkv()
    {
        byte[] data = [0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>空流不得判出任何格式。</summary>
    [Fact]
    public void Detect_EmptyStream_ReturnsUnknown()
    {
        FormatDetector.Detect(new MemoryMediaStream([])).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>纯随机字节（无任何已知魔数）不得误判。</summary>
    [Fact]
    public void Detect_RandomBytes_ReturnsUnknown()
    {
        var data = new byte[512];
        for (int i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 37 + 11) % 256);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>
    /// 签名检查按 MP4 → AVI → FLV → EBML → TS 的固定顺序短路，
    /// 因此同时具备 ftyp 与 TS 同步字节的数据判为 MP4。
    /// </summary>
    /// <remarks>
    /// 这条固化的是「顺序即优先级」这一实现约定：容器签名比 TS 同步字节更特异，
    /// 先判特异签名可避免把恰好含 0x47 的普通文件误判成传输流。
    /// </remarks>
    [Fact]
    public void Detect_FtypAndTsSyncBytes_ReturnsMp4BecauseSignatureOrderWins()
    {
        var data = new byte[400];
        data[4] = (byte)'f';
        data[5] = (byte)'t';
        data[6] = (byte)'y';
        data[7] = (byte)'p';
        data[0] = 0x47;
        data[188] = 0x47;
        data[376] = 0x47;

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MP4);
    }
}
