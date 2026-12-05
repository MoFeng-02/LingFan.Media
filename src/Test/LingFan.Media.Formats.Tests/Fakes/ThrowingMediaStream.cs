using LingFan.Media.Abstractions;

namespace LingFan.Media.Formats.Tests.Fakes;

/// <summary>
/// 读取时抛 <see cref="IOException"/> 的流替身。
/// </summary>
/// <remarks>
/// 用于验证「探测期间的 I/O 失败必须降级为 Unknown，而不是把异常漏给调用方」这条契约。
/// 该分支无法用返回值伪造——必须真的让读取抛出来，才能证明 catch 生效。
/// </remarks>
public sealed class ThrowingMediaStream : IMediaStream
{
    private readonly Exception _failure;

    /// <summary>以指定异常构造。</summary>
    /// <param name="failure">读取时抛出的异常。</param>
    public ThrowingMediaStream(Exception failure) => _failure = failure;

    /// <summary>固定为 0。</summary>
    public long Position => 0;

    /// <summary>固定为 -1（长度不可求）。</summary>
    public long Length => -1;

    /// <summary>声明为可定位，以便进入真正的读取路径。</summary>
    public bool CanSeek => true;

    /// <summary>无地址形式。</summary>
    public string? Location => null;

    /// <summary>无网络请求头。</summary>
    public IReadOnlyDictionary<string, string>? SuggestedOpenHeaders => null;

    /// <summary>同步读取——总是抛。</summary>
    /// <param name="buffer">目标缓冲。</param>
    /// <returns>永不返回。</returns>
    public int Read(Span<byte> buffer) => throw _failure;

    /// <summary>异步读取——总是抛。</summary>
    /// <param name="buffer">目标缓冲。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>永不返回。</returns>
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => throw _failure;

    /// <summary>建连为无操作。</summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>已完成的 Task。</returns>
    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>定位到 0（探测结束后的回退必须能成功）。</summary>
    /// <param name="offset">相对偏移。</param>
    /// <param name="origin">基准。</param>
    /// <returns>0。</returns>
    public long Seek(long offset, SeekOrigin origin) => 0;

    /// <summary>关闭为无操作。</summary>
    public void Close() { }
}
