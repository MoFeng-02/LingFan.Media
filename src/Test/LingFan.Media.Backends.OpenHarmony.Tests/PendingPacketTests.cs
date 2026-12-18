using LingFan.Media.Abstractions;
using LingFan.Media.Backends.OpenHarmony.Decoders;

namespace LingFan.Media.Backends.OpenHarmony.Tests;

// 待喂包快照判据：管线在 DecodeAsync 返回后立即 Dispose 原包并归还其租借缓冲，
// 解码器留队重试的包必须是独立副本。红的时候说明快照又引用了调用方内存或丢了元数据。
public class PendingPacketTests
{
    private static byte[] Pattern(int n)
    {
        var data = new byte[n];
        for (int i = 0; i < n; i++) data[i] = (byte)(i % 251);
        return data;
    }

    [Fact]
    public void CopyFrom_SourceDisposedAndMemoryOverwritten_SnapshotKeepsOriginalBytes()
    {
        var source = Pattern(4096);
        var expected = source.ToArray();
        var ts = TimeSpan.FromMilliseconds(133.333);
        var duration = TimeSpan.FromMilliseconds(33.333);
        using var packet = new MediaPacket(0, source, ts, duration, keyFrame: true);

        using var snapshot = PendingPacket.CopyFrom(packet);
        packet.Dispose();
        // 模拟 ArrayPool 复用：原包释放后同一段内存被新数据覆盖。
        Array.Fill(source, (byte)0xFF);

        snapshot.Data.ToArray().Should().Equal(expected);
        snapshot.Timestamp.Should().Be(ts);
        snapshot.Duration.Should().Be(duration);
        snapshot.KeyFrame.Should().BeTrue();
    }

    [Fact]
    public void Dispose_Twice_DoesNotThrow()
    {
        using var packet = new MediaPacket(0, Pattern(256), TimeSpan.Zero, TimeSpan.Zero, keyFrame: false);
        var snapshot = PendingPacket.CopyFrom(packet);

        snapshot.Dispose();
        var act = () => snapshot.Dispose();

        act.Should().NotThrow();
    }

    [Fact]
    public void CopyFrom_EmptyPayload_PreservesLengthAndMetadata()
    {
        var ts = TimeSpan.FromSeconds(2);
        using var packet = new MediaPacket(1, ReadOnlyMemory<byte>.Empty, ts, TimeSpan.Zero, keyFrame: false);

        using var snapshot = PendingPacket.CopyFrom(packet);

        snapshot.Data.Length.Should().Be(0);
        snapshot.Timestamp.Should().Be(ts);
        snapshot.KeyFrame.Should().BeFalse();
    }
}
