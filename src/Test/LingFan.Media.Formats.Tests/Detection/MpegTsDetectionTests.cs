using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Formats.Detection;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.Tests.Detection;

/// <summary>
/// <see cref="FormatDetector"/> 的 MPEG-TS 同步字节扫描：连续命中判据、起始偏移容错、误报抑制。
/// </summary>
/// <remarks>
/// <para>MPEG-TS 没有文件头魔数，只能靠「每 188 字节一个 0x47」的周期性来认。这条判据天生容易误报：
/// 任何含若干 0x47 的文件都可能偶然满足。因此本类用例的重点是「凑不满连续命中数时绝不认」，
/// 而不是「认出来了」。</para>
/// <para>期望的命中阈值取自实现约定（连续 3 个同步字节），并逐边界核对：2 个不够、3 个刚好。</para>
/// </remarks>
public sealed class MpegTsDetectionTests
{
    private const byte Sync = 0x47;
    private const int PacketSize = 188;

    /// <summary>构造指定长度的全零数据，并在给定偏移写入同步字节。</summary>
    /// <param name="length">数据总长度。</param>
    /// <param name="syncOffsets">写入 0x47 的偏移。</param>
    /// <returns>数据字节。</returns>
    private static byte[] WithSyncBytes(int length, params int[] syncOffsets)
    {
        var data = new byte[length];
        foreach (int offset in syncOffsets)
            data[offset] = Sync;
        return data;
    }

    /// <summary>三个等距同步字节（0/188/376）应判为 TS。</summary>
    [Fact]
    public void Detect_ThreeEquallySpacedSyncBytes_ReturnsTs()
    {
        byte[] data = WithSyncBytes(377, 0, PacketSize, PacketSize * 2);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.TS);
    }

    /// <summary>只有两个同步字节（命中数不足）时不得判为 TS——两个巧合太常见。</summary>
    [Fact]
    public void Detect_TwoSyncBytesOnly_ReturnsUnknown()
    {
        byte[] data = WithSyncBytes(376, 0, PacketSize);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>同步字节恰好位于数据末尾之外（长度差一字节）时不得判为 TS。</summary>
    /// <remarks>这条钉住「读不到的字节不算命中」：少一个字节就少一个证据。</remarks>
    [Fact]
    public void Detect_ThirdSyncByteOneByteBeyondEnd_ReturnsUnknown()
    {
        byte[] data = WithSyncBytes(376, 0, PacketSize);
        data[375].Should().Be(0, "构造前提：第 376 字节不在同步位置");

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>流从非零偏移开始（录制文件常见）时仍应识别——扫描不止于 offset 0。</summary>
    [Fact]
    public void Detect_SyncBytesStartAtNonZeroOffset_ReturnsTs()
    {
        const int start = 100;
        byte[] data = WithSyncBytes(start + PacketSize * 2 + 1, start, start + PacketSize, start + PacketSize * 2);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.TS);
    }

    /// <summary>长度不足一个包加一字节（188）时直接放弃扫描，不得越界判为 TS。</summary>
    [Fact]
    public void Detect_ShorterThanOnePacketPlusOne_ReturnsUnknown()
    {
        byte[] data = WithSyncBytes(188, 0, 94);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>间隔不是 188 的多个同步字节不得判为 TS——周期性是这条判据的全部依据。</summary>
    [Fact]
    public void Detect_SyncBytesAtWrongInterval_ReturnsUnknown()
    {
        byte[] data = WithSyncBytes(600, 0, 100, 200, 300);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>
    /// 对抗性输入：整个缓冲全是 0x47 时必须仍然判为 TS（这是合法形态），
    /// 但不得因此让「只有零星 0x47」的数据也通过。
    /// </summary>
    /// <remarks>
    /// 两条用例成对存在，证明判据是按「等距周期」而非「0x47 出现次数」生效的：
    /// 全 0x47 天然满足等距，零星的 0x47 只能凑出一次命中。
    /// </remarks>
    [Fact]
    public void Detect_AllBytesAreSync_ReturnsTs()
    {
        var data = new byte[800];
        Array.Fill(data, Sync);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.TS);
    }

    /// <summary>仅 5 个 0x47 散布在 4KB 内（无 188 周期）不得判为 TS。</summary>
    [Fact]
    public void Detect_FewScatteredSyncBytes_ReturnsUnknown()
    {
        byte[] data = WithSyncBytes(4096, 7, 500, 900, 1500, 2000);

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }

    /// <summary>
    /// 逐字段篡改：把三个同步字节中的中间一个改成别的值后，
    /// 从 offset 0 起只剩一次命中，应退回 Unknown。
    /// </summary>
    /// <remarks>证明判据对「中间断一个」敏感，而不是只看首尾。</remarks>
    [Fact]
    public void Detect_MiddleSyncByteTampered_ReturnsUnknown()
    {
        byte[] data = WithSyncBytes(377, 0, PacketSize * 2);
        data[PacketSize] = 0x46;

        FormatDetector.Detect(new MemoryMediaStream(data)).Should().Be(ContainerFormat.Unknown);
    }
}
