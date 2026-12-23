using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Core.Tests.Playback;

/// <summary>视频帧通道的订阅快照与外部观察者异常隔离测试。</summary>
public sealed class FrameChannelTests
{
    [Fact]
    public void Emit_StableSubscriptions_ReusesSnapshot()
    {
        var channel = new FrameChannel();
        var sink = new CountingSink();
        using IDisposable subscription = channel.Subscribe(sink);
        using var frame = new VideoFrame();
        channel.Emit(frame);
        sink.Calls = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();

        channel.Emit(frame);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        sink.Calls.Should().Be(1);
        allocated.Should().BeLessThanOrEqualTo(64);
    }

    [Fact]
    public void Emit_AfterSubscriptionChanges_UsesNewSnapshot()
    {
        var channel = new FrameChannel();
        var first = new CountingSink();
        var second = new CountingSink();
        using IDisposable firstSubscription = channel.Subscribe(first);
        using IDisposable secondSubscription = channel.Subscribe(second);
        using var frame = new VideoFrame();

        secondSubscription.Dispose();
        channel.Emit(frame);

        first.Calls.Should().Be(1);
        second.Calls.Should().Be(0);
    }

    [Fact]
    public void DelegateFrameSink_OneObserverThrows_LaterObserversStillRun()
    {
        int laterCalls = 0;
        Action<VideoFrame> handlers = _ => throw new InvalidOperationException("observer");
        handlers += _ => laterCalls++;
        var sink = new DelegateFrameSink(handlers);
        using var frame = new VideoFrame();

        sink.OnFrame(frame);

        laterCalls.Should().Be(1);
    }

    private sealed class CountingSink : IFrameSink
    {
        public int Calls { get; set; }
        public void OnFrame(VideoFrame frame) => Calls++;
    }
}
