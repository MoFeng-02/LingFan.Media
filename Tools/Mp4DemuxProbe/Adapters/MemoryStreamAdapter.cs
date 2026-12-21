namespace Mp4DemuxProbe;

/// <summary>
/// 测试用内存媒体流：把合成 box 字节包装为 <see cref="IMediaStream"/>，
/// 供离线判据直接驱动解析器（零文件、零原生依赖）。
/// </summary>
internal sealed class MemoryStreamAdapter : IMediaStream
{
    private readonly MemoryStream _inner;
    private bool _closed;

    /// <summary>以合成字节构造。</summary>
    /// <param name="data">完整文件字节。</param>
    public MemoryStreamAdapter(byte[] data) => _inner = new MemoryStream(data, writable: false);

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_inner.Read(buffer.Span));
    }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>同步读（契约同步边界；本探针解析路径全走 ReadAsync，此实现供契约完备）。</summary>
    /// <param name="buffer">目标缓冲。</param>
    /// <returns>实际读取字节数。</returns>
    public int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return _inner.Read(buffer);
    }

    /// <inheritdoc/>
    public long Length => _inner.Length;

    /// <inheritdoc/>
    public long Position => _inner.Position;

    /// <inheritdoc/>
    public bool CanSeek => true;

    /// <inheritdoc/>
    public string? Location => null;

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;

    /// <inheritdoc/>
    public long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return _inner.Seek(offset, origin);
    }

    /// <inheritdoc/>
    public void Close() => _closed = true;
}