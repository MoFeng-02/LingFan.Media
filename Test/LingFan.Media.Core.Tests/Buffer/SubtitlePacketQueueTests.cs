using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests;

/// <summary>
/// <see cref="SubtitlePacketQueue"/> 的容量语义与生命周期：满时拒绝入队而非阻塞、拒绝时移交所有权
/// 给调用方、Clear 释放包、Complete 后出队排空、Reset 恢复写入并保持构造时容量。
/// </summary>
/// <remarks>
/// 字幕包不参与播放节奏，队列满时宁可丢也不能卡住解封装线程——用例因此断言「拒绝」而非「等待」。
/// 拒绝必须如实反映在返回值上：调用方据此释放包，返回值永远为真会让被丢弃的包既不进队也不释放。
/// Reset 后容量若退回默认值，自定义容量的调用方会在 Seek 后突然获得不同行为，这类漂移不会报错只会难查。
/// </remarks>
public sealed class SubtitlePacketQueueTests
{
    private static MediaPacket Packet(int index) =>
        new(index, new byte[8], TimeSpan.FromMilliseconds(index * 100),
            TimeSpan.FromMilliseconds(100), true);

    /// <summary>新队列为空。</summary>
    [Fact]
    public void NewQueue_IsEmpty()
    {
        new SubtitlePacketQueue().Count.Should().Be(0);
    }

    /// <summary>入队出队保持先进先出，计数同步。</summary>
    [Fact]
    public void TryEnqueueAndDequeue_PreservesFifoOrder()
    {
        var queue = new SubtitlePacketQueue(capacity: 4);
        queue.TryEnqueue(Packet(0)).Should().BeTrue();
        queue.TryEnqueue(Packet(1)).Should().BeTrue();

        queue.Count.Should().Be(2);
        queue.TryDequeue(out MediaPacket? first).Should().BeTrue();
        queue.TryDequeue(out MediaPacket? second).Should().BeTrue();

        first!.TrackIndex.Should().Be(0);
        second!.TrackIndex.Should().Be(1);
        queue.Count.Should().Be(0);
    }

    /// <summary>空队列出队返回 false。</summary>
    [Fact]
    public void TryDequeue_OnEmptyQueue_ReturnsFalse()
    {
        var queue = new SubtitlePacketQueue(capacity: 4);

        queue.TryDequeue(out MediaPacket? packet).Should().BeFalse();

        packet.Should().BeNull();
    }

    /// <summary>容量满时写入被拒绝（返回 false），不阻塞也不抛。</summary>
    [Fact]
    public void TryEnqueue_WhenFull_ReturnsFalseWithoutBlocking()
    {
        var queue = new SubtitlePacketQueue(capacity: 2);
        queue.TryEnqueue(Packet(0));
        queue.TryEnqueue(Packet(1));

        bool accepted = queue.TryEnqueue(Packet(2));

        accepted.Should().BeFalse();
        queue.Count.Should().Be(2);
    }

    /// <summary>被拒绝的包所有权仍在调用方手里：未被释放，可直接 Dispose。</summary>
    [Fact]
    public void TryEnqueue_WhenFull_LeavesRejectedPacketOwnedByCaller()
    {
        var queue = new SubtitlePacketQueue(capacity: 1);
        queue.TryEnqueue(Packet(0));
        MediaPacket rejected = Packet(1);

        queue.TryEnqueue(rejected).Should().BeFalse();

        rejected.IsDisposed.Should().BeFalse();
        rejected.Dispose();
        rejected.IsDisposed.Should().BeTrue();
    }

    /// <summary>丢弃后仍能正常出队已接受的包（丢的是新包不是旧包）。</summary>
    [Fact]
    public void TryEnqueue_WhenFull_KeepsExistingPackets()
    {
        var queue = new SubtitlePacketQueue(capacity: 1);
        queue.TryEnqueue(Packet(0));
        queue.TryEnqueue(Packet(1));

        queue.TryDequeue(out MediaPacket? packet).Should().BeTrue();

        packet!.TrackIndex.Should().Be(0);
    }

    /// <summary>Clear 释放所有残留包。</summary>
    [Fact]
    public void Clear_DisposesAllPackets()
    {
        var queue = new SubtitlePacketQueue(capacity: 4);
        MediaPacket first = Packet(0);
        MediaPacket second = Packet(1);
        queue.TryEnqueue(first);
        queue.TryEnqueue(second);

        queue.Clear();

        queue.Count.Should().Be(0);
        first.IsDisposed.Should().BeTrue();
        second.IsDisposed.Should().BeTrue();
    }

    /// <summary>Complete 后残留包仍可取完，取空后入队被拒。</summary>
    [Fact]
    public void Complete_DrainsRemainingThenRejectsWrites()
    {
        var queue = new SubtitlePacketQueue(capacity: 4);
        queue.TryEnqueue(Packet(0));
        queue.Complete();

        queue.TryDequeue(out _).Should().BeTrue();
        queue.TryEnqueue(Packet(1)).Should().BeFalse();
    }

    /// <summary>Reset 恢复可写入状态并清空残留。</summary>
    [Fact]
    public void Reset_ReopensCompletedQueue()
    {
        var queue = new SubtitlePacketQueue(capacity: 4);
        queue.TryEnqueue(Packet(0));
        queue.Complete();

        queue.Reset();

        queue.Count.Should().Be(0);
        queue.TryEnqueue(Packet(1)).Should().BeTrue();
    }

    /// <summary>Reset 保持构造时容量，不退回默认值（自定义容量的调用方行为不得漂移）。</summary>
    [Fact]
    public void Reset_PreservesConfiguredCapacity()
    {
        var queue = new SubtitlePacketQueue(capacity: 3);
        queue.Reset();

        for (int i = 0; i < 3; i++)
            queue.TryEnqueue(Packet(i)).Should().BeTrue("第 {0} 个包应被接受", i);

        queue.TryEnqueue(Packet(3)).Should().BeFalse();
        queue.Count.Should().Be(3);
    }
}
