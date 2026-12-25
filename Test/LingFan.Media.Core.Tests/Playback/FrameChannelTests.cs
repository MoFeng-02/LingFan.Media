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
        allocated.Should().BeGreaterThan(0, "每个订阅者需要独立的只读资源视图");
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
    public void Emit_EachSinkGetsIndependentMetadataShell()
    {
        var channel = new FrameChannel();
        VideoFrame? firstSeen = null;
        channel.Subscribe(new RecordingSink(frame => firstSeen = frame));
        var second = new RecordingSink(_ => { });
        using IDisposable secondSubscription = channel.Subscribe(second);
        using var frame = new VideoFrame(
            1, 1, PixelFormat.YUV420P, new SoftwareFrameResource(1, 1, PixelFormat.YUV420P, 1),
            TimeSpan.FromSeconds(3), TimeSpan.Zero, keyFrame: true);

        channel.Emit(frame);

        firstSeen.Should().NotBeNull();
        firstSeen.Should().NotBeSameAs(frame);
        firstSeen!.Timestamp.Should().Be(frame.Timestamp);
        firstSeen.Resource.Should().NotBeSameAs(frame.Resource);
        second.LastFrame.Should().NotBeSameAs(firstSeen);
        second.LastFrame!.Timestamp.Should().Be(frame.Timestamp);
        frame.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public void Emit_SoftwareResource_CannotBeModifiedBySink()
    {
        var channel = new FrameChannel();
        byte observed = 0;
        byte mutated = 0;
        ISoftwareFrameResource? firstResource = null;
        channel.Subscribe(new RecordingSink(frame =>
        {
            var resource = (ISoftwareFrameResource)frame.Resource!;
            firstResource = resource;
            System.Runtime.InteropServices.MemoryMarshal.AsMemory(resource.ReadOnlyData).Span[0] = 99;
            mutated = resource.ReadOnlyData.Span[0];
        }));
        channel.Subscribe(new RecordingSink(frame =>
            observed = ((ISoftwareFrameResource)frame.Resource!).ReadOnlyData.Span[0]));
        using var frame = new VideoFrame(
            1, 1, PixelFormat.BGRA32, new SoftwareFrameResource(1, 1, PixelFormat.BGRA32, new byte[] { 7, 0, 0, 255 }),
            TimeSpan.Zero, TimeSpan.Zero, keyFrame: true);

        channel.Emit(frame);

        mutated.Should().Be(99);
        observed.Should().Be(7);
        ((SoftwareFrameResource)frame.Resource!).Data.Span[0].Should().Be(7);
        firstResource.Should().NotBeNull();
        firstResource!.TryCopy(out IFrameResource? disposedCopy).Should().BeFalse("借用副本在回调结束后已释放");
        disposedCopy.Should().BeNull();
    }

    [Fact]
    public void Emit_SharedResource_BorrowedViewsDoNotReleaseClonedReferences()
    {
        var channel = new FrameChannel();
        var resource = new ShareableResource();
        using var frame = new VideoFrame(
            2, 2, PixelFormat.RGBA32, resource, TimeSpan.Zero, TimeSpan.Zero, keyFrame: true);
        var clones = new List<VideoFrame>();
        channel.Subscribe(new DelegateFrameSink(borrowed =>
        {
            borrowed.TryClone(out VideoFrame? clone).Should().BeTrue();
            clones.Add(clone!);
        }));
        channel.Subscribe(new DelegateFrameSink(borrowed =>
        {
            borrowed.TryClone(out VideoFrame? clone).Should().BeTrue();
            clones.Add(clone!);
        }));

        channel.Emit(frame);
        resource.RefCount.Should().Be(3, "借用视图只释放视图，不释放尚未取得的资源引用");

        frame.Dispose();
        resource.RefCount.Should().Be(2, "原帧归还后仅保留两个克隆的引用");
        foreach (VideoFrame clone in clones)
            clone.TryRetain().Should().BeTrue();
        resource.RefCount.Should().Be(4);

        foreach (VideoFrame clone in clones)
        {
            clone.Release().Should().BeTrue();
            clone.Dispose();
        }

        resource.RefCount.Should().Be(0, "两个克隆释放后底层资源恰好归零");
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

    private sealed class ShareableResource : IShareableFrameResource
    {
        private int _refCount = 1;

        public int Width => 2;

        public int Height => 2;

        public PixelFormat Format => PixelFormat.RGBA32;

        public int RefCount => Volatile.Read(ref _refCount);

        public bool TryRetain()
        {
            int current;
            do
            {
                current = Volatile.Read(ref _refCount);
                if (current <= 0) return false;
            } while (Interlocked.CompareExchange(ref _refCount, current + 1, current) != current);
            return true;
        }

        public bool Release()
        {
            int current;
            do
            {
                current = Volatile.Read(ref _refCount);
                if (current <= 0) return false;
            } while (Interlocked.CompareExchange(ref _refCount, current - 1, current) != current);
            return true;
        }

        public void SetLastReleaseCallback(Action callback)
        {
        }

        public void Dispose() => Release();
    }

    private sealed class RecordingSink(Action<VideoFrame> onFrame) : IFrameSink
    {
        public VideoFrame? LastFrame { get; private set; }

        public void OnFrame(VideoFrame frame)
        {
            LastFrame = frame;
            onFrame(frame);
        }
    }
}
