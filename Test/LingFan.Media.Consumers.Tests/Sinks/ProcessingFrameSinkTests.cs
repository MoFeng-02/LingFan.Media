using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;
using NSubstitute;

namespace LingFan.Media.Consumers.Tests.Sinks;

/// <summary>
/// <see cref="ProcessingFrameSink"/> 的无头帧消费契约：GPU/CPU 路由、统一回调兜底、
/// 订阅生命周期（Attach 幂等换绑 / Detach / Dispose）、只读借用（不 Dispose 外部帧）。
/// </summary>
/// <remarks>
/// 失效面：路由分派错误会让 GPU 帧被当 CPU 帧读（或反之）；订阅泄漏会让已 Detach/Dispose 的 sink 继续收帧；
/// 若 sink 释放了借来的帧，多播下后续订阅方会读到已释放帧（use-after-free）。
/// 播放器以 NSubstitute 替身充当事件源——本组测的是 sink 自身行为，不是播放器。
/// </remarks>
public sealed class ProcessingFrameSinkTests
{
    private static VideoFrame CpuFrame()
    {
        var resource = new SoftwareFrameResource(4, 4, PixelFormat.BGRA32, 64);
        return new VideoFrame(4, 4, PixelFormat.BGRA32, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
    }

    private static VideoFrame GpuFrame(out IGpuTextureResource gpu)
    {
        gpu = Substitute.For<IGpuTextureResource>();
        return new VideoFrame(4, 4, PixelFormat.NV12, gpu,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
    }

    /// <summary>CPU 帧走 onCpu，且统一回调 onFrame 也触发。</summary>
    [Fact]
    public void Consume_CpuFrame_RoutesToCpuAndUnifiedCallback()
    {
        int cpu = 0, gpu = 0, unified = 0;
        using var sink = new ProcessingFrameSink(
            onFrame: _ => Interlocked.Increment(ref unified),
            onGpu: (_, _) => Interlocked.Increment(ref gpu),
            onCpu: (_, _) => Interlocked.Increment(ref cpu));

        sink.Consume(CpuFrame());

        cpu.Should().Be(1);
        gpu.Should().Be(0);
        unified.Should().Be(1);
    }

    /// <summary>GPU 帧走 onGpu（零拷贝句柄直给），不落 onCpu。</summary>
    [Fact]
    public void Consume_GpuFrame_RoutesToGpuAndUnifiedCallback()
    {
        int cpu = 0, gpu = 0, unified = 0;
        using var sink = new ProcessingFrameSink(
            onFrame: _ => Interlocked.Increment(ref unified),
            onGpu: (_, _) => Interlocked.Increment(ref gpu),
            onCpu: (_, _) => Interlocked.Increment(ref cpu));

        sink.Consume(GpuFrame(out _));

        gpu.Should().Be(1);
        cpu.Should().Be(0);
        unified.Should().Be(1);
    }

    /// <summary>非纹理 GPU 原生缓冲也走 onGpu，不要求实现纹理接口。</summary>
    [Fact]
    public void Consume_NonTextureGpuFrame_RoutesToGpuCallback()
    {
        IGpuFrameResource? seen = null;
        var cpuCalls = 0;
        var resource = Substitute.For<IGpuFrameResource>();
        using var frame = new VideoFrame(4, 4, PixelFormat.NV12, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
        using var sink = new ProcessingFrameSink(
            onGpu: (gpu, _) => seen = gpu,
            onCpu: (_, _) => cpuCalls++);

        sink.Consume(frame);

        seen.Should().BeSameAs(resource);
        cpuCalls.Should().Be(0);
    }

    /// <summary>只读借用：Consume 不得 Dispose 外部帧或其资源。</summary>
    [Fact]
    public void Consume_DoesNotDisposeBorrowedFrame()
    {
        using var sink = new ProcessingFrameSink(onFrame: _ => { });
        VideoFrame frame = CpuFrame();
        var resource = (SoftwareFrameResource)frame.Resource!;

        sink.Consume(frame);

        frame.IsDisposed.Should().BeFalse();
        resource.IsDisposed.Should().BeFalse();
    }

    /// <summary>无任何回调时 Consume 不抛（纯订阅占位）。</summary>
    [Fact]
    public void Consume_WithoutCallbacks_DoesNotThrow()
    {
        using var sink = new ProcessingFrameSink();

        var act = () => sink.Consume(CpuFrame());

        act.Should().NotThrow();
    }

    /// <summary>Attach 后播放器事件触发消费。</summary>
    [Fact]
    public void Attach_SubscribesToPlayerEvent()
    {
        var player = Substitute.For<IMediaPlayer>();
        int seen = 0;
        using var sink = new ProcessingFrameSink(onFrame: _ => Interlocked.Increment(ref seen));
        sink.Attach(player);

        player.VideoFrameAvailable += Raise.Event<Action<VideoFrame>>(CpuFrame());

        seen.Should().Be(1);
    }

    /// <summary>Attach 幂等换绑：改挂新播放器后，旧播放器事件不再触发。</summary>
    [Fact]
    public void Attach_RebindsAndDetachesPreviousPlayer()
    {
        var first = Substitute.For<IMediaPlayer>();
        var second = Substitute.For<IMediaPlayer>();
        int seen = 0;
        using var sink = new ProcessingFrameSink(onFrame: _ => Interlocked.Increment(ref seen));

        sink.Attach(first);
        sink.Attach(second);   // 应先解除 first

        first.VideoFrameAvailable += Raise.Event<Action<VideoFrame>>(CpuFrame());
        seen.Should().Be(0, "换绑后旧播放器不该再投递");

        second.VideoFrameAvailable += Raise.Event<Action<VideoFrame>>(CpuFrame());
        seen.Should().Be(1);
    }

    /// <summary>Detach 后事件不再触发。</summary>
    [Fact]
    public void Detach_UnsubscribesFromPlayerEvent()
    {
        var player = Substitute.For<IMediaPlayer>();
        int seen = 0;
        using var sink = new ProcessingFrameSink(onFrame: _ => Interlocked.Increment(ref seen));
        sink.Attach(player);
        sink.Detach();

        player.VideoFrameAvailable += Raise.Event<Action<VideoFrame>>(CpuFrame());

        seen.Should().Be(0);
    }

    /// <summary>Dispose 解除订阅；之后再 Attach 抛 ObjectDisposedException。</summary>
    [Fact]
    public void Dispose_UnsubscribesAndRejectsFurtherAttach()
    {
        var player = Substitute.For<IMediaPlayer>();
        int seen = 0;
        var sink = new ProcessingFrameSink(onFrame: _ => Interlocked.Increment(ref seen));
        sink.Attach(player);
        sink.Dispose();

        player.VideoFrameAvailable += Raise.Event<Action<VideoFrame>>(CpuFrame());
        seen.Should().Be(0);

        var act = () => sink.Attach(Substitute.For<IMediaPlayer>());
        act.Should().Throw<ObjectDisposedException>();
    }

    /// <summary>Attach null 播放器抛参数异常。</summary>
    [Fact]
    public void Attach_NullPlayer_Throws()
    {
        using var sink = new ProcessingFrameSink();

        var act = () => sink.Attach(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
