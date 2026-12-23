using System.Buffers.Binary;

namespace LingFan.Media.Formats.MP4.Container;

/// <summary>box 头解析结果。</summary>
/// <param name="Type">FourCC 类型（大端 uint，对照 <see cref="BoxTypes"/>）。</param>
/// <param name="PayloadOffset">载荷起始的绝对文件偏移。</param>
/// <param name="PayloadLength">载荷字节数（不含头）。</param>
/// <param name="TotalLength">含头的完整 box 字节数（用于推进到下一 box）。</param>
internal readonly record struct BoxHeader(uint Type, long PayloadOffset, long PayloadLength, long TotalLength);

/// <summary>
/// ISO BMFF box 头读取器（ISO/IEC 14496-12 第 4.2 节）：size(32) + type(32)，
/// size==1 追加 largesize(64)，size==0 表示延伸到文件末。
/// </summary>
/// <remarks>
/// <para><b>fail-closed</b>：头截断、size 小于头长、box 越过父边界或文件末，均抛
/// <see cref="NotSupportedException"/> 显式拒绝（由回退中间件交其他解封装后端），不静默截短。</para>
/// <para>读取经 <see cref="IMediaStream.ReadAsync"/>（真 I/O 异步）；定位经同步
/// <see cref="IMediaStream.Seek"/>（契约规定的同步定位边界）。</para>
/// </remarks>
internal static class BoxReader
{
    /// <summary>读取当前位置的 box 头并把流定位到载荷起点。</summary>
    /// <param name="stream">媒体流（须可定位；调用前流位置即 box 起点）。</param>
    /// <param name="limit">父容器边界（绝对偏移）；顶层用流长度。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>解析出的 box 头。</returns>
    /// <exception cref="NotSupportedException">头截断或尺寸声明非法/越界。</exception>
    public static async ValueTask<BoxHeader> ReadHeaderAsync(IMediaStream stream, long limit, CancellationToken ct)
    {
        long start = stream.Position;
        if (start < 0 || start > limit || limit - start < 8)
            throw new NotSupportedException($"box 头越过容器边界（offset={start}, limit={limit}）。");

        var head = new byte[8];
        await ReadExactAsync(stream, head, ct).ConfigureAwait(false);
        uint size32 = BinaryPrimitives.ReadUInt32BigEndian(head);
        uint type = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4));

        long headerLength = 8;
        long totalLength;
        if (size32 == 1)
        {
            // largesize 扩展头必须先完整落在父容器内，再发起第二次读取。
            if (limit - start < 16)
                throw new NotSupportedException($"box largesize 头越过容器边界（offset={start}, limit={limit}）。");
            var large = new byte[8];
            await ReadExactAsync(stream, large, ct).ConfigureAwait(false);
            headerLength = 16;
            ulong large64 = BinaryPrimitives.ReadUInt64BigEndian(large);
            if (large64 > long.MaxValue)
                throw new NotSupportedException($"box largesize 超出可寻址范围（type={type:X8}）。");
            totalLength = (long)large64;
        }
        else if (size32 == 0)
        {
            // size==0：本 box 延伸到文件末（仅允许作为末 box）
            if (stream.Length < 0)
                throw new NotSupportedException("长度未知的流不支持 size==0 的开放 box。");
            totalLength = stream.Length - start;
        }
        else
        {
            totalLength = size32;
        }

        if (totalLength < headerLength)
            throw new NotSupportedException($"box size 小于头长（type={type:X8}, size={totalLength}）。");
        if (totalLength > limit - start)
            throw new NotSupportedException($"box 越过容器边界（type={type:X8}, size={totalLength}, limit={limit}）。");

        return new BoxHeader(type, start + headerLength, totalLength - headerLength, totalLength);
    }

    /// <summary>把流定位到 box 之后的下一 box 起点（跳过未消费的 box）。</summary>
    /// <param name="stream">媒体流。</param>
    /// <param name="header">已读取的 box 头。</param>
    public static void SkipBox(IMediaStream stream, BoxHeader header)
        => stream.Seek(header.PayloadOffset + header.PayloadLength, SeekOrigin.Begin);

    /// <summary>读取整个 box 载荷到托管数组（仅供小型元数据 box；mdat 数据不走此路径）。</summary>
    /// <param name="stream">媒体流（位置任意，内部先定位到载荷起点）。</param>
    /// <param name="header">目标 box 头。</param>
    /// <param name="maxBytes">载荷上限（防损坏声明导致超大分配）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>载荷字节数组。</returns>
    /// <exception cref="NotSupportedException">载荷超过上限。</exception>
    public static async ValueTask<byte[]> ReadPayloadAsync(IMediaStream stream, BoxHeader header, int maxBytes, CancellationToken ct)
    {
        if (header.PayloadLength < 0 || header.PayloadOffset < 0)
            throw new NotSupportedException($"box 载荷范围非法（type={header.Type:X8}）。");
        if (header.PayloadLength > maxBytes)
            throw new NotSupportedException($"box 载荷 {header.PayloadLength} 字节超过上限 {maxBytes}（type={header.Type:X8}）。");
        stream.Seek(header.PayloadOffset, SeekOrigin.Begin);
        var payload = new byte[(int)header.PayloadLength];
        await ReadExactAsync(stream, payload, ct).ConfigureAwait(false);
        return payload;
    }

    /// <summary>读满缓冲；流提前结束即抛显式拒绝（截断文件不静默补零）。</summary>
    /// <param name="stream">媒体流。</param>
    /// <param name="buffer">目标缓冲。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="NotSupportedException">流在填满前结束。</exception>
    public static async ValueTask ReadExactAsync(IMediaStream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int filled = 0;
        while (filled < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer[filled..], ct).ConfigureAwait(false);
            if (n <= 0)
                throw new NotSupportedException($"流提前结束：期望 {buffer.Length} 字节，实得 {filled}。");
            filled += n;
        }
    }
}