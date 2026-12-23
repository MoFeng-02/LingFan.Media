using System.Buffers.Binary;
using AwesomeAssertions;
using LingFan.Media.Formats.MP4.Container;
using LingFan.Media.TestSupport;

namespace LingFan.Media.Formats.MP4.Tests;

/// <summary>
/// <see cref="BoxReader"/> 的 box 头边界判定与载荷读取语义。
/// </summary>
/// <remarks>
/// 全部用例走真实内存流（<see cref="MemoryMediaStream"/>）而非 mock 返回值：
/// 边界拒绝的条件由真实读写位置驱动，mock 无法伪造出「读到一半流结束」这种时序。
/// </remarks>
public sealed class BoxReaderTests
{
    private const uint FtypType = 0x6674_7970;

    private static byte[] Box(uint size32, uint type, params byte[] payload)
    {
        var head = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(head, size32);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), type);
        return [.. head, .. payload];
    }

    /// <summary>普通 32 位 size 的 box 应正确切出载荷偏移与长度。</summary>
    [Fact]
    public async Task ReadHeaderAsync_RegularSize_ReturnsOffsets()
    {
        byte[] data = Box(16, FtypType, [1, 2, 3, 4, 5, 6, 7, 8]);
        var stream = new MemoryMediaStream(data);

        BoxHeader header = await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        header.Type.Should().Be(FtypType);
        header.PayloadOffset.Should().Be(8);
        header.PayloadLength.Should().Be(8);
        header.TotalLength.Should().Be(16);
        stream.Position.Should().Be(8);
    }

    /// <summary>size==1 时以 largesize 的 64 位值为完整长度，头长 16 字节。</summary>
    [Fact]
    public async Task ReadHeaderAsync_LargeSize_UsesSixtyFourBitLength()
    {
        var head = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(head, 1);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), FtypType);
        BinaryPrimitives.WriteUInt64BigEndian(head.AsSpan(8), 24);
        byte[] data = [.. head, .. new byte[8]];
        var stream = new MemoryMediaStream(data);

        BoxHeader header = await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        header.PayloadOffset.Should().Be(16);
        header.PayloadLength.Should().Be(8);
        header.TotalLength.Should().Be(24);
    }

    /// <summary>size==0 表示 box 延伸到文件末。</summary>
    [Fact]
    public async Task ReadHeaderAsync_ZeroSize_ExtendsToStreamEnd()
    {
        byte[] data = Box(0, FtypType, [9, 9, 9, 9]);
        var stream = new MemoryMediaStream(data);

        BoxHeader header = await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        header.TotalLength.Should().Be(12);
        header.PayloadLength.Should().Be(4);
    }

    /// <summary>size 小于头长（8 字节）是非法声明，须拒绝。</summary>
    [Fact]
    public async Task ReadHeaderAsync_SizeSmallerThanHeader_Throws()
    {
        byte[] data = Box(4, FtypType);
        var stream = new MemoryMediaStream(data);

        Func<Task> act = async () =>
            await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("*size 小于头长*");
    }

    /// <summary>box 越过父容器边界时须拒绝，不得按声明的长度硬读。</summary>
    [Fact]
    public async Task ReadHeaderAsync_BoxBeyondLimit_Throws()
    {
        byte[] data = Box(32, FtypType, [0, 0, 0, 0]);
        var stream = new MemoryMediaStream(data);

        Func<Task> act = async () =>
            await BoxReader.ReadHeaderAsync(stream, limit: 16, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("*越过容器边界*");
    }

    /// <summary>剩余空间不足 8 字节时连头都读不出，须在读取前拒绝。</summary>
    [Fact]
    public async Task ReadHeaderAsync_InsufficientBytesForHeader_Throws()
    {
        byte[] data = [0, 0, 0];
        var stream = new MemoryMediaStream(data);

        Func<Task> act = async () =>
            await BoxReader.ReadHeaderAsync(stream, limit: 3, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("*box 头越过容器边界*");
    }

    /// <summary>载荷超过上限时须拒绝，避免损坏声明触发超大分配。</summary>
    [Fact]
    public async Task ReadPayloadAsync_OverLimit_Throws()
    {
        byte[] data = Box(16, FtypType, [1, 2, 3, 4, 5, 6, 7, 8]);
        var stream = new MemoryMediaStream(data);
        BoxHeader header = await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        Func<Task> act = async () =>
            await BoxReader.ReadPayloadAsync(stream, header, maxBytes: 4, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("*超过上限*");
    }

    /// <summary>载荷读取应从 PayloadOffset 起读满声明的长度。</summary>
    [Fact]
    public async Task ReadPayloadAsync_ReturnsPayloadBytes()
    {
        byte[] data = Box(16, FtypType, [1, 2, 3, 4, 5, 6, 7, 8]);
        var stream = new MemoryMediaStream(data);
        BoxHeader header = await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        byte[] payload = await BoxReader.ReadPayloadAsync(stream, header, maxBytes: 64, CancellationToken.None);

        payload.Should().Equal([1, 2, 3, 4, 5, 6, 7, 8]);
    }

    /// <summary>流在填满缓冲前结束须抛拒绝，不得返回部分数据。</summary>
    [Fact]
    public async Task ReadExactAsync_StreamEndsEarly_Throws()
    {
        var stream = new MemoryMediaStream([1, 2, 3]);
        var buffer = new byte[8];

        Func<Task> act = async () => await BoxReader.ReadExactAsync(stream, buffer, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("*流提前结束*");
    }

    /// <summary>父容器只剩 8 字节时，largesize 必须在第二次读取前被拒绝。</summary>
    [Fact]
    public async Task ReadHeaderAsync_TruncatedLargeSizeHeader_ThrowsBeforeReadingPayload()
    {
        byte[] data = Box(1, FtypType);
        var stream = new MemoryMediaStream(data);

        Func<Task> act = async () => await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>().WithMessage("*largesize 头越过容器边界*");
        stream.Position.Should().Be(8);
    }

    /// <summary>起始偏移与声明末端相加溢出时，仍须按越界拒绝。</summary>
    [Fact]
    public async Task ReadHeaderAsync_LengthEndOverflow_ThrowsNotSupported()
    {
        byte[] data = Box(1, FtypType, [0, 0, 0, 0, 0, 0, 0, 0]);
        BinaryPrimitives.WriteUInt64BigEndian(data.AsSpan(8), ulong.MaxValue - 1);
        var stream = new MemoryMediaStream(data);

        Func<Task> act = async () => await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    /// <summary>SkipBox 应把流定位到 box 之后的下一 box 起点。</summary>
    [Fact]
    public async Task SkipBox_MovesToNextBoxStart()
    {
        byte[] data = Box(16, FtypType, [0, 0, 0, 0, 0, 0, 0, 0]);
        var stream = new MemoryMediaStream(data);
        BoxHeader header = await BoxReader.ReadHeaderAsync(stream, data.Length, CancellationToken.None);

        BoxReader.SkipBox(stream, header);

        stream.Position.Should().Be(16);
    }
}
