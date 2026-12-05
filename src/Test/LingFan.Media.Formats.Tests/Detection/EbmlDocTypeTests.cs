using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats.Detection;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.Tests.Detection;

/// <summary>
/// <see cref="FormatDetector"/> 的 EBML DocType 解包：WebM 与 Matroska 的区分、VINT 长度编码、
/// 搜索窗口上限、以及「判不出就兜底 Matroska」的取向。
/// </summary>
/// <remarks>
/// <para>EBML 没有独立于 Matroska 的魔数：两者共享同一段 EBML 头，只能靠 DocType 字符串区分。
/// 因此这条判据的正确性完全落在「DocType 元素怎么定位、size 怎么解、值怎么比」三步上。</para>
/// <para>DocType 元素 ID 为 0x4282，数据为 ASCII 串，size 用 EBML VINT 编码。
/// 期望字节按 EBML 规范手工构造，不经生产代码路径生成。</para>
/// <para>兜底取向值得注意：解不出 DocType 时返回 Matroska 而非 Unknown。
/// 这是有意的——EBML 家族里 Matroska 是超集，判成 Matroska 后由后端按实际内容再判；
/// 若返回 Unknown 反而会丢掉「这确实是 EBML」这条已确定的信息。</para>
/// </remarks>
public sealed class EbmlDocTypeTests
{
    /// <summary>EBML 头魔数（0x1A45DFA3）。</summary>
    private static readonly byte[] EbmlMagic = [0x1A, 0x45, 0xDF, 0xA3];

    /// <summary>DocType 元素 ID（0x4282）。</summary>
    private static readonly byte[] DocTypeId = [0x42, 0x82];

    /// <summary>
    /// 构造 EBML 头 + DocType 元素。
    /// </summary>
    /// <param name="docTypeValue">DocType 字符串的 ASCII 字节。</param>
    /// <param name="sizePrefix">VINT 长度前缀；为 null 时按单字节规范编码自动生成。</param>
    /// <returns>完整数据字节。</returns>
    private static byte[] WithDocType(byte[] docTypeValue, byte[]? sizePrefix = null)
    {
        byte[] prefix = sizePrefix ?? [(byte)(0x80 | docTypeValue.Length)];
        return [.. EbmlMagic, .. DocTypeId, .. prefix, .. docTypeValue];
    }

    /// <summary>DocType 为 webm 时应识别为 WebM。</summary>
    [Fact]
    public void Detect_DocTypeWebm_ReturnsWebM()
    {
        byte[] data = WithDocType("webm"u8.ToArray());

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.WebM);
    }

    /// <summary>DocType 为 matroska 时应识别为 Matroska。</summary>
    [Fact]
    public void Detect_DocTypeMatroska_ReturnsMkv()
    {
        byte[] data = WithDocType("matroska"u8.ToArray());

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>DocType 是其它已知或未知串时兜底为 Matroska。</summary>
    /// <param name="value">DocType 字符串。</param>
    [Theory]
    [InlineData("foo")]
    [InlineData("webm2")]
    [InlineData("WEBM")]
    [InlineData("matroska2")]
    public void Detect_DocTypeOtherValue_ReturnsMkv(string value)
    {
        byte[] data = WithDocType(System.Text.Encoding.ASCII.GetBytes(value));

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>大小写敏感：DocType 比较是逐字节相等，不归一化大小写。</summary>
    /// <remarks>
    /// 这条固化的是「不做启发式归一」：EBML 规范里 DocType 是大小写敏感的固定串，
    /// 对 WEBM 这种非规范写法按未知处理，比猜测它想表达什么更安全。
    /// </remarks>
    [Fact]
    public void Detect_DocTypeUppercaseWebm_ReturnsMkvNotWebM()
    {
        byte[] data = WithDocType("WEBM"u8.ToArray());

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>VINT 用两字节编码同一个长度时，应解出相同的 DocType 值。</summary>
    /// <remarks>
    /// 0x40 0x04 是「2 字节 VINT，数据位 0b0000000000000100 = 4」的非最简编码。
    /// 规范允许这种写法，解析器必须按前导零位数而不是按最简形式判长度。
    /// </remarks>
    [Fact]
    public void Detect_TwoByteVintSize_ReturnsWebM()
    {
        byte[] data = WithDocType("webm"u8.ToArray(), [0x40, 0x04]);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.WebM);
    }

    /// <summary>VINT 用三字节编码时同样应解出正确长度。</summary>
    [Fact]
    public void Detect_ThreeByteVintSize_ReturnsWebM()
    {
        byte[] data = WithDocType("webm"u8.ToArray(), [0x20, 0x00, 0x04]);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.WebM);
    }

    /// <summary>声明长度大于实际剩余字节时不得越界读取，兜底 Matroska。</summary>
    /// <remarks>这是对抗性输入：声称 8 字节但只给 4 字节。越界读会把相邻内存当 DocType 值。</remarks>
    [Fact]
    public void Detect_DeclaredSizeExceedsRemainingBytes_ReturnsMkv()
    {
        byte[] data = [.. EbmlMagic, .. DocTypeId, 0x88, .. "webm"u8];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>声明长度为零时 DocType 值为空串，不匹配任何已知值，兜底 Matroska。</summary>
    [Fact]
    public void Detect_ZeroLengthDocType_ReturnsMkv()
    {
        byte[] data = [.. EbmlMagic, .. DocTypeId, 0x80];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>DocType 出现在 256 字节搜索窗口之外时不得被采纳——窗口外一律不看。</summary>
    /// <remarks>
    /// 这是「窗口上限」的边界：把同一个 webm 值从偏移 4 推到偏移 300，
    /// 结果必须从 WebM 退化为兜底的 Matroska。证明判据真的受 256 上限约束，
    /// 而不是碰巧扫描到。
    /// </remarks>
    [Fact]
    public void Detect_DocTypeBeyondSearchWindow_ReturnsMkv()
    {
        var data = new byte[400];
        EbmlMagic.CopyTo(data, 0);
        DocTypeId.CopyTo(data, 300);
        data[302] = 0x84;
        "webm"u8.CopyTo(data.AsSpan(303));

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.MKV);
    }

    /// <summary>DocType 恰好位于搜索窗口内（偏移 250）时应被采纳。</summary>
    /// <remarks>与上一条成对：证明边界是「窗口内采纳、窗口外不采纳」，而不是一刀切拒绝。</remarks>
    [Fact]
    public void Detect_DocTypeJustInsideSearchWindow_ReturnsWebM()
    {
        var data = new byte[400];
        EbmlMagic.CopyTo(data, 0);
        DocTypeId.CopyTo(data, 250);
        data[252] = 0x84;
        "webm"u8.CopyTo(data.AsSpan(253));

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.WebM);
    }

    /// <summary>出现多个 DocType 元素时以第一个为准，后续不再覆盖。</summary>
    [Fact]
    public void Detect_MultipleDocTypeElements_FirstOneWins()
    {
        byte[] data =
        [
            .. EbmlMagic,
            .. DocTypeId, 0x84, .. "webm"u8,
            .. DocTypeId, 0x88, .. "matroska"u8,
        ];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.WebM);
    }

    /// <summary>只有 3 个字节的 EBML 魔数前缀（不完整）时不得判为 EBML 家族。</summary>
    [Fact]
    public void Detect_TruncatedEbmlMagic_ReturnsUnknown()
    {
        byte[] data = [0x1A, 0x45, 0xDF];

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>EBML 魔数正确但后面紧跟的数据不足以构成 DocType 元素时兜底 Matroska。</summary>
    [Fact]
    public void Detect_EbmlMagicOnly_ReturnsMkv()
    {
        FormatDetector.Detect(new MemoryMediaStream(EbmlMagic)).Should().Be(ContainerFormat.MKV);
    }
}
