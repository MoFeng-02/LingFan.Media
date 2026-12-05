namespace LingFan.Media.TestSupport;

/// <summary>
/// 基于内存字节的 <see cref="LingFan.Media.Abstractions.IMediaStream"/> 测试替身。
/// </summary>
/// <remarks>
/// <para>只实现解析与探测所需的语义：顺序读、绝对定位、长度、关闭幂等。建连为无操作。</para>
/// <para>用真实字节而非 mock 返回值，是为了让「越界即抛」「读到流尾返回 0」这类行为
/// 由真实读写位置驱动，而不是由预设返回值伪造出来。</para>
/// </remarks>
public sealed class MemoryMediaStream : LingFan.Media.Abstractions.IMediaStream
{
    private readonly byte[] _data;
    private readonly bool _canSeek;
    private long _position;
    private bool _disposed;

    /// <summary>以给定字节内容构造，初始位置为 0。</summary>
    /// <param name="data">底层字节。</param>
    /// <param name="canSeek">
    /// 是否声明为可定位。传 false 用于验证「不可定位流跳过探测」的契约分支——
    /// 该分支不能靠 mock 返回值伪造，必须由真实的 <see cref="CanSeek"/> 与 <see cref="Seek"/> 行为驱动。
    /// </param>
    public MemoryMediaStream(byte[] data, bool canSeek = true)
    {
        _data = data;
        _canSeek = canSeek;
    }

    /// <summary>当前读取位置。</summary>
    public long Position => _position;

    /// <summary>流总长度。</summary>
    public long Length => _data.Length;

    /// <summary>是否可定位（构造时指定）。</summary>
    public bool CanSeek => _canSeek;

    /// <summary>内存流无地址形式。</summary>
    public string? Location => null;

    /// <summary>内存流无网络请求头。</summary>
    public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;

    /// <summary>同步读取。</summary>
    /// <param name="buffer">目标缓冲。</param>
    /// <returns>实际读取字节数，0 表示流结束。</returns>
    public int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int available = (int)Math.Max(0, _data.Length - _position);
        int n = Math.Min(available, buffer.Length);
        _data.AsSpan((int)_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    /// <summary>异步读取（内存流同步完成）。</summary>
    /// <param name="buffer">目标缓冲。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>实际读取字节数，0 表示流结束。</returns>
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return new ValueTask<int>(Read(buffer.Span));
    }

    /// <summary>内存流建连为无操作。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已完成的 Task。</returns>
    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>定位到指定偏移。</summary>
    /// <param name="offset">相对偏移。</param>
    /// <param name="origin">基准。</param>
    /// <returns>定位后的绝对位置。</returns>
    /// <exception cref="NotSupportedException">构造时声明为不可定位。</exception>
    public long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_canSeek)
            throw new NotSupportedException("不可定位流不支持 Seek。");
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _data.Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
            throw new IOException($"定位目标为负（target={target}）。");
        _position = target;
        return _position;
    }

    /// <summary>关闭流（幂等）。</summary>
    public void Close() => _disposed = true;
}
