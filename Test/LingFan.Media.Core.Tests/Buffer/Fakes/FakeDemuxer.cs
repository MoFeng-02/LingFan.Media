using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// 可控的解封装器替身：按序吐出脚本化的数据包，脚本用尽后停在阻塞读上等取消。
/// </summary>
/// <remarks>
/// <para>用阻塞读而不是立即返回 null，是为了让缓冲管理器的读取循环停在「仍在读」的形态上——
/// 立即流末会直接转到就绪并关闭通道，那样就测不到「读满阈值前不就绪」「取消能中断阻塞读」这类语义。</para>
/// <para>阻塞读刻意走 <see cref="Task.Delay(TimeSpan, CancellationToken)"/> 并传入取消令牌：
/// 真实的解封装器在等待 I/O 时也响应取消，替身照此实现，「停止能否让读取循环退出」才是有效检验。</para>
/// </remarks>
internal sealed class FakeDemuxer : IMediaDemuxer
{
    private readonly Queue<MediaPacket?> _script = new();
    private int _readCount;

    /// <summary>脚本用尽后是否停在阻塞读上（默认是）。</summary>
    public bool BlockWhenExhausted { get; set; } = true;

    /// <summary>读取时抛出的异常（非 null 时优先于脚本）。</summary>
    public Exception? ThrowOnRead { get; set; }

    /// <summary>已被读取的包数。</summary>
    public int ReadCount => _readCount;

    /// <summary>收到的定位请求。</summary>
    public List<TimeSpan> SeekRequests { get; } = [];

    /// <summary>关闭次数。</summary>
    public int CloseCount { get; private set; }

    /// <summary>释放次数（同步与异步共用计数）。</summary>
    public int DisposeCount { get; private set; }

    /// <summary>追加一个数据包到脚本末尾。</summary>
    public FakeDemuxer Enqueue(MediaPacket? packet)
    {
        _script.Enqueue(packet);
        return this;
    }

    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public Task OpenAsync(IMediaStream stream, CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc />
    public IReadOnlyList<MediaTrack> Tracks => [];

    /// <inheritdoc />
    public MediaMetadata Metadata => new();

    /// <inheritdoc />
    public ValueTask<MediaPacket?> ReadPacketAsync(CancellationToken ct = default)
    {
        _readCount++;

        if (ThrowOnRead is not null)
            throw ThrowOnRead;

        if (_script.Count > 0)
            return ValueTask.FromResult(_script.Dequeue());

        return BlockWhenExhausted ? BlockAsync(ct) : ValueTask.FromResult<MediaPacket?>(null);
    }

    /// <inheritdoc />
    public Task<bool> SeekAsync(TimeSpan position, CancellationToken ct = default)
    {
        SeekRequests.Add(position);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public void Close() => CloseCount++;

    /// <inheritdoc />
    public void Dispose() => DisposeCount++;

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        return ValueTask.CompletedTask;
    }

    private static async ValueTask<MediaPacket?> BlockAsync(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return null;
    }
}
