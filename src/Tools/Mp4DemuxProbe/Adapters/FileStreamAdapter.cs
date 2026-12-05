namespace Mp4DemuxProbe;

/// <summary>
/// 测试用文件媒体流：把 <see cref="FileStream"/> 包装为 <see cref="IMediaStream"/>，
/// 供真实文件判据驱动解析器（读走 ReadAsync 真异步）。
/// </summary>
internal sealed class FileStreamAdapter : IMediaStream
{
    private readonly FileStream _inner;
    private bool _closed;

    /// <summary>以已打开的文件流构造。</summary>
    /// <param name="inner">文件流（useAsync 打开）。</param>
    public FileStreamAdapter(FileStream inner) => _inner = inner;

    /// <inheritdoc/>
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        return _inner.ReadAsync(buffer, ct);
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
    public bool CanSeek => _inner.CanSeek;

    /// <inheritdoc/>
    public string? Location => _inner.Name;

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