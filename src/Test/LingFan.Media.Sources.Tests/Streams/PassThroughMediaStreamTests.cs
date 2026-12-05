using AwesomeAssertions;

namespace LingFan.Media.Sources.Tests;

/// <summary>
/// <see cref="PassThroughMediaStream"/> 的定位语义与生命周期：可定位流以底层位置为权威、
/// 不可定位流以内部计数为准、关闭后所有操作抛 <see cref="ObjectDisposedException"/>。
/// </summary>
/// <remarks>
/// 解封装器依赖 Position 判断读取进度；不可定位流上读到错误的 Position 会让 seek 表算出错误偏移。
/// 用例因此分别对可定位与不可定位两种底层流断言同一批操作，而不是只测其中一种。
/// 真实网络流的阻塞行为归探针，这里用内存流模拟两种能力。
/// </remarks>
public sealed class PassThroughMediaStreamTests
{
    private static PassThroughMediaStream Seekable(byte[] data, bool owns = false) =>
        new(new StreamMediaSource(new MemoryStream(data), "seekable", ownsStream: owns));

    private static PassThroughMediaStream NonSeekable(byte[] data, bool owns = false) =>
        new(new StreamMediaSource(new NonSeekableStream(data), "non-seekable", ownsStream: owns));

    /// <summary>可定位流的长度与位置直接取自底层。</summary>
    [Fact]
    public void Seekable_LengthAndPosition_MirrorUnderlying()
    {
        var stream = Seekable(new byte[128]);

        stream.CanSeek.Should().BeTrue();
        stream.Length.Should().Be(128);
        stream.Position.Should().Be(0);
    }

    /// <summary>不可定位流的长度报告 -1（未知），位置从 0 起按读取字节累加。</summary>
    [Fact]
    public void NonSeekable_ReportsUnknownLengthAndCountsBytes()
    {
        var stream = NonSeekable(new byte[128]);

        stream.CanSeek.Should().BeFalse();
        stream.Length.Should().Be(-1);
        stream.Position.Should().Be(0);

        stream.Read(new byte[10]);

        stream.Position.Should().Be(10);
    }

    /// <summary>同步读取推进不可定位流的位置；读到末尾后不再增长。</summary>
    [Fact]
    public void NonSeekable_ReadAtEnd_DoesNotAdvancePosition()
    {
        var stream = NonSeekable(new byte[4]);
        stream.Read(new byte[4]);

        int read = stream.Read(new byte[4]);

        read.Should().Be(0);
        stream.Position.Should().Be(4);
    }

    /// <summary>空缓冲区按契约返回 0，且不推进位置。</summary>
    [Fact]
    public void Read_EmptyBuffer_ReturnsZeroWithoutAdvancing()
    {
        var stream = NonSeekable(new byte[8]);

        stream.Read([]).Should().Be(0);

        stream.Position.Should().Be(0);
    }

    /// <summary>异步读取与同步读取使用同一套位置语义。</summary>
    [Fact]
    public async Task NonSeekable_ReadAsync_AdvancesPosition()
    {
        var stream = NonSeekable(new byte[16]);

        int read = await stream.ReadAsync(new byte[6], TestContext.Current.CancellationToken);

        read.Should().Be(6);
        stream.Position.Should().Be(6);
    }

    /// <summary>异步空缓冲区同样返回 0。</summary>
    [Fact]
    public async Task ReadAsync_EmptyBuffer_ReturnsZero()
    {
        var stream = NonSeekable(new byte[8]);

        int read = await stream.ReadAsync(Memory<byte>.Empty, TestContext.Current.CancellationToken);

        read.Should().Be(0);
        stream.Position.Should().Be(0);
    }

    /// <summary>可定位流的 Seek 交给底层，并返回新位置。</summary>
    [Fact]
    public void Seekable_Seek_MovesUnderlyingPosition()
    {
        var stream = Seekable(new byte[64]);

        long position = stream.Seek(32, SeekOrigin.Begin);

        position.Should().Be(32);
        stream.Position.Should().Be(32);
    }

    /// <summary>可定位流按当前位置相对移动。</summary>
    [Fact]
    public void Seekable_SeekFromCurrent_IsRelative()
    {
        var stream = Seekable(new byte[64]);
        stream.Seek(16, SeekOrigin.Begin);

        stream.Seek(8, SeekOrigin.Current).Should().Be(24);
    }

    /// <summary>不可定位流在 Seek 处明确拒绝，而不是抛出底层实现相关的异常。</summary>
    [Fact]
    public void NonSeekable_Seek_ThrowsNotSupported()
    {
        var stream = NonSeekable(new byte[8]);

        var act = () => stream.Seek(0, SeekOrigin.Begin);

        act.Should().Throw<NotSupportedException>().WithMessage("*不可定位*");
    }

    /// <summary>透传流没有地址语义，也不提供建议打开头。</summary>
    [Fact]
    public void LocationAndSuggestedHeaders_AreNull()
    {
        var stream = Seekable(new byte[8]);

        stream.Location.Should().BeNull();
        stream.SuggestedOpenHeaders.Should().BeNull();
    }

    /// <summary>底层流已就绪，建连为无操作且立即完成。</summary>
    [Fact]
    public async Task ConnectAsync_CompletesImmediately()
    {
        var stream = Seekable(new byte[8]);

        Task task = stream.ConnectAsync(TestContext.Current.CancellationToken);

        task.IsCompletedSuccessfully.Should().BeTrue();
        await task;
    }

    /// <summary>不接管所有权时关闭不释放底层流（调用方仍可继续使用）。</summary>
    [Fact]
    public void Close_WithoutOwnership_KeepsUnderlyingStreamUsable()
    {
        var underlying = new MemoryStream(new byte[8]);
        var stream = new PassThroughMediaStream(new StreamMediaSource(underlying, "s"));

        stream.Close();

        underlying.CanRead.Should().BeTrue();
        underlying.WriteByte(1);
    }

    /// <summary>接管所有权时关闭释放底层流。</summary>
    [Fact]
    public void Close_WithOwnership_DisposesUnderlyingStream()
    {
        var underlying = new MemoryStream(new byte[8]);
        var stream = new PassThroughMediaStream(
            new StreamMediaSource(underlying, "s", ownsStream: true));

        stream.Close();

        var act = () => underlying.WriteByte(1);
        act.Should().Throw<ObjectDisposedException>();
    }

    /// <summary>重复关闭幂等，不抛。</summary>
    [Fact]
    public void Close_CalledTwice_IsIdempotent()
    {
        var stream = Seekable(new byte[8]);

        stream.Close();
        var act = () => stream.Close();

        act.Should().NotThrow();
    }

    /// <summary>关闭后属性访问抛 <see cref="ObjectDisposedException"/>。</summary>
    [Fact]
    public void AfterClose_PropertiesThrow()
    {
        var stream = Seekable(new byte[8]);
        stream.Close();

        var length = () => stream.Length;
        var position = () => stream.Position;
        var canSeek = () => stream.CanSeek;

        length.Should().Throw<ObjectDisposedException>();
        position.Should().Throw<ObjectDisposedException>();
        canSeek.Should().Throw<ObjectDisposedException>();
    }

    /// <summary>关闭后读写与定位一律抛 <see cref="ObjectDisposedException"/>。</summary>
    [Fact]
    public void AfterClose_OperationsThrow()
    {
        var stream = Seekable(new byte[8]);
        stream.Close();

        var read = () => stream.Read(new byte[4]);
        var seek = () => stream.Seek(0, SeekOrigin.Begin);

        read.Should().Throw<ObjectDisposedException>();
        seek.Should().Throw<ObjectDisposedException>();
    }

    /// <summary>不可定位的底层流：读成功但不支持定位与长度查询。</summary>
    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private int _offset;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int remaining = data.Length - _offset;
            int take = Math.Min(count, remaining);
            if (take <= 0)
                return 0;

            Array.Copy(data, _offset, buffer, offset, take);
            _offset += take;
            return take;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
