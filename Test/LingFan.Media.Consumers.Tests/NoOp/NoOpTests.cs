using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Consumers;

namespace LingFan.Media.Consumers.Tests.NoOp;

/// <summary>
/// 无头 NoOp 渲染器 / 音频输出的安全空操作契约：不触碰原生设备、不释放借来的帧、
/// 无头呈现延迟为零（供同步器计算呈现提前量）。
/// </summary>
/// <remarks>
/// 失效面：NoOp 若误释放帧会破坏多播所有权；PresentationLatency 若非零会让无头同步器引入虚假呈现提前量。
/// </remarks>
public sealed class NoOpTests
{
    private static VideoFrame CpuFrame()
    {
        var resource = new SoftwareFrameResource(4, 4, PixelFormat.BGRA32, 64);
        return new VideoFrame(4, 4, PixelFormat.BGRA32, resource,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(33), true);
    }

    /// <summary>无头呈现延迟为零（无真实上屏，供 Synchronizer 呈现提前量）。</summary>
    [Fact]
    public void NoOpVideoRenderer_PresentationLatencyIsZero()
    {
        using var renderer = new NoOpVideoRenderer();

        renderer.PresentationLatency.Should().Be(TimeSpan.Zero);
    }

    /// <summary>Present 为空操作：不抛、不释放借来的帧。</summary>
    [Fact]
    public void NoOpVideoRenderer_Present_DoesNotDisposeBorrowedFrame()
    {
        using var renderer = new NoOpVideoRenderer();
        VideoFrame frame = CpuFrame();

        var act = () => renderer.Present(frame);

        act.Should().NotThrow();
        frame.IsDisposed.Should().BeFalse();
    }

    /// <summary>生命周期空操作不抛（Initialize/Attach/Detach/Clear/Dispose）。</summary>
    [Fact]
    public async Task NoOpVideoRenderer_LifecycleIsSafeNoOp()
    {
        var renderer = new NoOpVideoRenderer();

        await renderer.InitializeAsync(TestContext.Current.CancellationToken);
        renderer.Attach(null!);
        renderer.Detach();
        renderer.Clear();
        renderer.Dispose();
        await renderer.DisposeAsync();
    }

    /// <summary>NoOp 音频输出实现可实时节流标记，且延迟为零。</summary>
    [Fact]
    public void NoOpAudioOutput_IsRealtimePacedWithZeroLatency()
    {
        using var output = new NoOpAudioOutput();

        output.Should().BeAssignableTo<IRealtimePacedOutput>();
        output.Latency.Should().Be(TimeSpan.Zero);
    }

    /// <summary>Fastest（不实时节流）下 Submit 瞬时返回不抛。</summary>
    [Fact]
    public void NoOpAudioOutput_FastestSubmit_DoesNotThrow()
    {
        using var output = new NoOpAudioOutput();
        output.Initialize(44100, 2);
        output.PaceRealTime = false;
        var frame = new AudioFrame(new byte[4096], 44100, 2, SampleFormat.S16,
            TimeSpan.Zero, TimeSpan.FromMilliseconds(23), 1024);

        var act = () => output.Submit(frame);

        act.Should().NotThrow();
    }
}
