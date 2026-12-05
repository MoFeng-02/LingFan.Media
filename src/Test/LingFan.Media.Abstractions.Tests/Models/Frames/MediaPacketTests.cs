using AwesomeAssertions;
using LingFan.Media.Abstractions;
using NSubstitute;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="MediaPacket"/> 的所有权移交：解码帧资源被 Take 之后不再由 packet 释放，
/// 零拷贝所有者在 Dispose 时释放一次，重复 Dispose 幂等。
/// </summary>
/// <remarks>
/// 移交语义错的表现是「纹理被 packet 提前销毁」——渲染线程拿到已释放句柄，
/// 失败点与根因相距甚远。用例因此直接断言资源是否被释放，而不只看 packet 状态。
/// </remarks>
public sealed class MediaPacketTests
{
    private static MediaPacket Packet(IFrameResource? decoded = null, IDisposable? owner = null) =>
        new(0, new byte[16], TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true,
            dataOwner: owner, decodedFrameResource: decoded);

    /// <summary>携带解码帧资源时 HasDecodedFrameResource 为 true。</summary>
    [Fact]
    public void HasDecodedFrameResource_WithResource_ReturnsTrue()
    {
        Packet(new TestResource()).HasDecodedFrameResource.Should().BeTrue();
    }

    /// <summary>纯压缩 packet 无解码帧资源。</summary>
    [Fact]
    public void HasDecodedFrameResource_WithoutResource_ReturnsFalse()
    {
        Packet().HasDecodedFrameResource.Should().BeFalse();
    }

    /// <summary>Take 之后 packet 不再持有该资源，HasDecodedFrameResource 转 false。</summary>
    [Fact]
    public void TakeDecodedFrameResource_TransfersOwnership()
    {
        var resource = new TestResource();
        MediaPacket packet = Packet(resource);

        IFrameResource? taken = packet.TakeDecodedFrameResource();

        taken.Should().BeSameAs(resource);
        packet.HasDecodedFrameResource.Should().BeFalse();
        packet.DecodedFrameResource.Should().BeNull();
    }

    /// <summary>重复 Take 只有首次返回非 null（原子交换）。</summary>
    [Fact]
    public void TakeDecodedFrameResource_CalledTwice_SecondReturnsNull()
    {
        MediaPacket packet = Packet(new TestResource());

        packet.TakeDecodedFrameResource().Should().NotBeNull();
        packet.TakeDecodedFrameResource().Should().BeNull();
    }

    /// <summary>无解码帧资源时 Take 返回 null，不抛。</summary>
    [Fact]
    public void TakeDecodedFrameResource_WithoutResource_ReturnsNull()
    {
        Packet().TakeDecodedFrameResource().Should().BeNull();
    }

    /// <summary>Dispose 释放未被取走的解码帧资源。</summary>
    [Fact]
    public void Dispose_WithUntakenResource_DisposesIt()
    {
        var resource = new TestResource();
        MediaPacket packet = Packet(resource);

        packet.Dispose();

        resource.Disposed.Should().BeTrue();
    }

    /// <summary>已 Take 的资源不由 packet 释放（调用方负责）。</summary>
    [Fact]
    public void Dispose_AfterTake_DoesNotDisposeTakenResource()
    {
        var resource = new TestResource();
        MediaPacket packet = Packet(resource);
        packet.TakeDecodedFrameResource();

        packet.Dispose();

        resource.Disposed.Should().BeFalse();
    }

    /// <summary>Dispose 释放零拷贝数据所有者一次。</summary>
    [Fact]
    public void Dispose_DataOwner_DisposedOnce()
    {
        IDisposable owner = Substitute.For<IDisposable>();
        MediaPacket packet = Packet(owner: owner);

        packet.Dispose();

        owner.Received(1).Dispose();
    }

    /// <summary>重复 Dispose 幂等：数据所有者不会被释放第二次。</summary>
    [Fact]
    public void Dispose_CalledTwice_ReleasesOwnerOnce()
    {
        IDisposable owner = Substitute.For<IDisposable>();
        MediaPacket packet = Packet(owner: owner);

        packet.Dispose();
        packet.Dispose();

        owner.Received(1).Dispose();
        packet.IsDisposed.Should().BeTrue();
    }

    /// <summary>构造后字段原样保留，供解码器读取轨道与直通参数。</summary>
    [Fact]
    public void Constructor_CopiesFields()
    {
        var packet = new MediaPacket(3, new byte[] { 1, 2, 3 },
            TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(40), false,
            width: 1280, height: 720, stride: 5120,
            sampleRate: 48000, channels: 2, format: SampleFormat.F32);

        packet.TrackIndex.Should().Be(3);
        packet.Data.Length.Should().Be(3);
        packet.Timestamp.Should().Be(TimeSpan.FromMilliseconds(500));
        packet.Duration.Should().Be(TimeSpan.FromMilliseconds(40));
        packet.KeyFrame.Should().BeFalse();
        packet.Width.Should().Be(1280);
        packet.Height.Should().Be(720);
        packet.Stride.Should().Be(5120);
        packet.SampleRate.Should().Be(48000);
        packet.Channels.Should().Be(2);
        packet.Format.Should().Be(SampleFormat.F32);
    }

    /// <summary>可被释放的最小资源，记录是否收到 Dispose。</summary>
    private sealed class TestResource : IFrameResource
    {
        public bool Disposed { get; private set; }

        public int Width => 4;

        public int Height => 4;

        public PixelFormat Format => PixelFormat.YUV420P;

        public void Dispose() => Disposed = true;
    }
}
