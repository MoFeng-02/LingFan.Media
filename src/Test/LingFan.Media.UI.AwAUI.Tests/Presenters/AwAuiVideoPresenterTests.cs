using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using LingFan.Media.Abstractions;
using LingFan.Media.UI.AwAUI;
using MediaPixelFormat = LingFan.Media.Abstractions.PixelFormat;

namespace LingFan.Media.UI.AwAUI.Tests;

// 呈现器语义判据：一致发布、帧计数、被替换位图延迟到 UI 线程帧节拍释放（在途渲染不读已释放像素）、
// 不支持帧的跳过计数、释放后拒绝且回收全部保留位图。
// 红的时候说明发布未到达 Surface、延迟释放代数错（过早释放→渲染线程读已回收内存；不释放→泄漏）或状态计数失真。
public class AwAuiVideoPresenterTests
{
    private sealed class StubTarget : IRenderTarget
    {
        public RenderTargetType Type => RenderTargetType.Custom;
        public RenderHandleType HandleType => RenderHandleType.None;
        public object NativeHandle => this;
        public int Width => 0;
        public int Height => 0;
        public float Scale => 1f;
    }

    private sealed class NoopOwner : IDisposable
    {
        public void Dispose() { }
    }

    private static VideoFrame MakeGrayFrame(byte y, int width = 2, int height = 2)
    {
        // NV12：Y 平面 width*height 全为 y；UV 平面全 128（无色度）；单帧字节数 = w*h + w*ceil(h/2)。
        int uvRows = (height + 1) / 2;
        var data = new byte[width * height + width * uvRows];
        Array.Fill(data, y, 0, width * height);
        Array.Fill(data, (byte)128, width * height, width * uvRows);
        var resource = new SoftwareFrameResource(width, height, MediaPixelFormat.NV12, new Memory<byte>(data));
        return new VideoFrame(width, height, MediaPixelFormat.NV12, resource, TimeSpan.Zero, TimeSpan.Zero, true);
    }

    private static Bitmap? Presented(AwAuiVideoPresenter presenter) => presenter.Surface.AcquireLatestFrame()?.SoftwareFallback;

    [Fact]
    public void TryPresent_FirstFrame_PublishesToSurfaceAndCounts()
    {
        using var presenter = new AwAuiVideoPresenter();
        using var frame = MakeGrayFrame(235);

        bool ok = presenter.TryPresent(frame);

        ok.Should().BeTrue();
        presenter.PresentedFrames.Should().Be(1);
        presenter.SkippedFrames.Should().Be(0);
        presenter.Surface.Size.Should().Be(new PixelSize(2, 2));
        var bitmap = Presented(presenter);
        bitmap.Should().NotBeNull();
        bitmap!.IsDisposed.Should().BeFalse();
        var pixel = bitmap.GetRow(0).Slice(0, 4);
        pixel[0].Should().Be(255);
        pixel[1].Should().Be(255);
        pixel[2].Should().Be(255);
        pixel[3].Should().Be(255);
    }

    [Fact]
    public void TryPresent_ReplacedBitmapsWaitForRenderTickBeforeDisposal()
    {
        using var presenter = new AwAuiVideoPresenter();
        using var frameWhite = MakeGrayFrame(235);
        using var frameBlack = MakeGrayFrame(16);
        using var frameGray = MakeGrayFrame(126);

        presenter.TryPresent(frameWhite);
        var first = Presented(presenter)!;
        presenter.TryPresent(frameBlack);
        var second = Presented(presenter)!;
        second.Should().NotBeSameAs(first);
        presenter.TryPresent(frameGray);
        var third = Presented(presenter)!;

        first.IsDisposed.Should().BeFalse("发布新帧时在途渲染仍可能读取被替换的位图");
        second.IsDisposed.Should().BeFalse("发布新帧时在途渲染仍可能读取被替换的位图");
        third.IsDisposed.Should().BeFalse();
        presenter.PresentedFrames.Should().Be(3);

        presenter.OnRenderTick(new GpuViewportFrameEventArgs(
            presenter.Surface, new PixelSize(2, 2), 1.0, TimeSpan.Zero));

        first.IsDisposed.Should().BeTrue("UI 线程帧节拍开始时上一帧渲染已完成，应回收更早的位图");
        second.IsDisposed.Should().BeTrue("被替换的位图在帧节拍开始处回收");
        third.IsDisposed.Should().BeFalse("最新发布的位图仍由 Surface 持有");
        var pixel = third.GetRow(0).Slice(0, 4);
        pixel[0].Should().Be(128);
        pixel[3].Should().Be(255);
    }

    [Fact]
    public void TryPresent_UnsupportedFrame_ReturnsFalseIncrementsSkippedAndKeepsSurfaceEmpty()
    {
        using var presenter = new AwAuiVideoPresenter();
        using var frame = new VideoFrame(2, 2, MediaPixelFormat.BGRA32,
            new SoftwareFrameResource(2, 2, MediaPixelFormat.BGRA32, new Memory<byte>(new byte[16])),
            TimeSpan.Zero, TimeSpan.Zero, true);

        bool ok = presenter.TryPresent(frame);

        ok.Should().BeFalse();
        presenter.PresentedFrames.Should().Be(0);
        presenter.SkippedFrames.Should().Be(1);
        Presented(presenter).Should().BeNull();
    }

    [Fact]
    public void TryPresent_NullFrame_Throws()
    {
        using var presenter = new AwAuiVideoPresenter();

        var act = () => presenter.TryPresent(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Dispose_ReleasesSurfaceAndRetainedBitmaps_ThenTryPresentReturnsFalse()
    {
        using var frameA = MakeGrayFrame(235);
        using var frameB = MakeGrayFrame(16);
        var presenter = new AwAuiVideoPresenter();
        presenter.TryPresent(frameA);
        var first = Presented(presenter)!;
        presenter.TryPresent(frameB);
        var second = Presented(presenter)!;

        presenter.Dispose();
        presenter.Dispose();

        presenter.Surface.IsDisposed.Should().BeTrue();
        first.IsDisposed.Should().BeTrue();
        second.IsDisposed.Should().BeTrue();
        presenter.TryPresent(frameA).Should().BeFalse();
        presenter.SkippedFrames.Should().Be(0, "已释放后不改变统计");
    }

    [Fact]
    public void Present_WithoutAttach_DropsFrameAndLeavesSurfaceEmpty()
    {
        using var presenter = new AwAuiVideoPresenter();
        using var frame = MakeGrayFrame(235);

        presenter.Present(frame);

        presenter.PresentedFrames.Should().Be(0);
        ((IAwAuiVideoStats)presenter).DroppedFrames.Should().Be(1);
        Presented(presenter).Should().BeNull();
    }

    [Fact]
    public void AttachThenPresent_PublishesBitmapAndReportsCpuStats()
    {
        using var presenter = new AwAuiVideoPresenter();
        using var frame = MakeGrayFrame(235);
        presenter.Attach(new StubTarget());

        presenter.Present(frame);

        var stats = (IAwAuiVideoStats)presenter;
        presenter.PresentedFrames.Should().Be(1);
        stats.SoftwareFramesSeen.Should().Be(1);
        stats.BitmapPresented.Should().Be(1);
        stats.GpuImportedPresented.Should().Be(0);
        stats.CpuReadbackFrames.Should().Be(0);
        stats.DroppedFrames.Should().Be(0);
        Presented(presenter).Should().NotBeNull();
    }

    [Fact]
    public async Task WaitForInteropAsync_ReportsNoGpuInterop()
    {
        using var presenter = new AwAuiVideoPresenter();

        bool ready = await presenter.WaitForInteropAsync(
            TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);

        ready.Should().BeFalse();
    }
}
