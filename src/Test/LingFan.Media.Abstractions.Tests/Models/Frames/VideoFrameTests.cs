using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="VideoFrame"/> 的访问模式与所有权：Retain/Clone 走共享引用、Copy 走独立拷贝、
/// Reset 先释放旧资源再复位、Dispose 幂等。
/// </summary>
/// <remarks>
/// 这些语义决定「帧被渲染线程和管线同时持有」时资源何时真正释放。
/// 访问模式标错会让某一方提前释放纹理，表现为随机黑屏而非稳定失败。
/// </remarks>
public sealed class VideoFrameTests
{
    private static SoftwareFrameResource Resource() =>
        new(4, 4, PixelFormat.YUV420P, new byte[64]);

    private static VideoFrame Frame(IFrameResource? resource = null) =>
        new(4, 4, PixelFormat.YUV420P, resource ?? Resource(),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(33), true);

    /// <summary>新建帧为所有权转移模式（唯一所有者）。</summary>
    [Fact]
    public void NewFrame_AccessModeIsOwnedTransfer()
    {
        Frame().AccessMode.Should().Be(FrameAccessMode.OwnedTransfer);
    }

    /// <summary>TryRetain 成功后访问模式转为共享引用，底层计数加一。</summary>
    [Fact]
    public void TryRetain_Succeeds_SwitchesToSharedReference()
    {
        var resource = Resource();
        VideoFrame frame = Frame(resource);

        frame.TryRetain().Should().BeTrue();

        frame.AccessMode.Should().Be(FrameAccessMode.SharedReference);
        resource.RefCount.Should().Be(2);
    }

    /// <summary>资源不可共享时 TryRetain 返回 false，访问模式不变。</summary>
    [Fact]
    public void TryRetain_NonShareableResource_ReturnsFalse()
    {
        VideoFrame frame = Frame(new PlainResource());

        frame.TryRetain().Should().BeFalse();

        frame.AccessMode.Should().Be(FrameAccessMode.OwnedTransfer);
    }

    /// <summary>已释放的资源上 TryRetain 返回 false（不虚报成功）。</summary>
    [Fact]
    public void TryRetain_DisposedResource_ReturnsFalse()
    {
        var resource = Resource();
        VideoFrame frame = Frame(resource);
        resource.Release();

        frame.TryRetain().Should().BeFalse();
    }

    /// <summary>TryClone 共享同一资源实例并多持一份引用，产物为共享引用模式。</summary>
    [Fact]
    public void TryClone_SharesResourceAndRetains()
    {
        var resource = Resource();
        VideoFrame frame = Frame(resource);

        frame.TryClone(out VideoFrame? clone).Should().BeTrue();

        clone.Should().NotBeNull();
        clone!.Resource.Should().BeSameAs(resource);
        clone.AccessMode.Should().Be(FrameAccessMode.SharedReference);
        resource.RefCount.Should().Be(2);
    }

    /// <summary>克隆产物元数据按值复制，不共享可写属性。</summary>
    [Fact]
    public void TryClone_CopiesMetadataByValue()
    {
        var rotated = new VideoFrame(8, 6, PixelFormat.NV12, Resource(),
            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(40), false,
            new VideoColorInfo(ColorStandard.Bt709, ColorRange.Limited, ColorTransfer.SdrVideo), 90);

        rotated.TryClone(out VideoFrame? clone).Should().BeTrue();

        clone!.Width.Should().Be(8);
        clone.Height.Should().Be(6);
        clone.Format.Should().Be(PixelFormat.NV12);
        clone.Timestamp.Should().Be(TimeSpan.FromSeconds(2));
        clone.Duration.Should().Be(TimeSpan.FromMilliseconds(40));
        clone.KeyFrame.Should().BeFalse();
        clone.RotationDegrees.Should().Be(90);
        clone.ColorInfo.Should().Be(rotated.ColorInfo);
    }

    /// <summary>资源不可共享时 TryClone 返回 false，clone 为 null。</summary>
    [Fact]
    public void TryClone_NonShareableResource_ReturnsFalse()
    {
        VideoFrame frame = Frame(new PlainResource());

        frame.TryClone(out VideoFrame? clone).Should().BeFalse();

        clone.Should().BeNull();
    }

    /// <summary>
    /// 带外部原生钉扎（DataOwner）时 TryClone fail-closed：克隆无法继承钉扎寿命，不得产出。
    /// </summary>
    [Fact]
    public void TryClone_WithExternalDataOwner_ReturnsFalse()
    {
        var resource = Resource();
        var owner = new DisposableOwner();
        VideoFrame frame = new(4, 4, PixelFormat.YUV420P, resource,
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(33), true,
            colorInfo: null, rotationDegrees: 0, dataOwner: owner);

        frame.TryClone(out VideoFrame? clone).Should().BeFalse();

        clone.Should().BeNull();
        resource.RefCount.Should().Be(1); // 未发生共享引用，不得虚增计数
        owner.Disposed.Should().BeFalse(); // 钉扎仍归原帧
    }

    /// <summary>带 DataOwner 的就地共享（TryRetain）不受影响：同一包装仍持钉扎。</summary>
    [Fact]
    public void TryRetain_WithExternalDataOwner_Succeeds()
    {
        var resource = Resource();
        VideoFrame frame = new(4, 4, PixelFormat.YUV420P, resource,
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(33), true,
            colorInfo: null, rotationDegrees: 0, dataOwner: new DisposableOwner());

        frame.TryRetain().Should().BeTrue();

        frame.AccessMode.Should().Be(FrameAccessMode.SharedReference);
        resource.RefCount.Should().Be(2);
    }

    /// <summary>带 DataOwner 的深拷贝（TryCopy）不受影响：副本独立内存，不依赖钉扎。</summary>
    [Fact]
    public void TryCopy_WithExternalDataOwner_ProducesIndependentCopy()
    {
        var resource = Resource();
        VideoFrame frame = new(4, 4, PixelFormat.YUV420P, resource,
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(33), true,
            colorInfo: null, rotationDegrees: 0, dataOwner: new DisposableOwner());

        frame.TryCopy(out VideoFrame? copy).Should().BeTrue();

        copy!.Resource.Should().NotBeSameAs(resource);
        copy.DataOwner.Should().BeNull();
    }

    /// <summary>TryCopy 产物独立拥有资源，源帧释放后副本仍可用。</summary>
    [Fact]
    public void TryCopy_ProducesIndependentResource()
    {
        var resource = Resource();
        VideoFrame frame = Frame(resource);

        frame.TryCopy(out VideoFrame? copy).Should().BeTrue();

        copy!.Resource.Should().NotBeSameAs(resource);
        copy.AccessMode.Should().Be(FrameAccessMode.OwnedTransfer);

        frame.Dispose();
        copy.IsDisposed.Should().BeFalse();
        copy.Dispose();
    }

    /// <summary>资源不支持拷贝时 TryCopy 返回 false。</summary>
    [Fact]
    public void TryCopy_NonCopyableResource_ReturnsFalse()
    {
        VideoFrame frame = Frame(new PlainResource());

        frame.TryCopy(out VideoFrame? copy).Should().BeFalse();

        copy.Should().BeNull();
    }

    /// <summary>
    /// 资源层拷贝产物改变像素格式与尺寸（如 GPU 帧回读为 BGRA32 CPU 副本）时，
    /// 副本帧外壳须采用产物资源的格式与尺寸，不得沿用原帧的 GPU 格式。
    /// </summary>
    [Fact]
    public void TryCopy_ResourceChangesFormatAndSize_CopyShellAdoptsResourceMetadata()
    {
        var source = new ReformattingResource();
        VideoFrame frame = new(4, 4, PixelFormat.NV12, source,
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(33), true);

        frame.TryCopy(out VideoFrame? copy).Should().BeTrue();

        copy!.Width.Should().Be(8);
        copy.Height.Should().Be(6);
        copy.Format.Should().Be(PixelFormat.BGRA32);
        copy.Resource.Should().BeSameAs(source.CopyResult);
        copy.Timestamp.Should().Be(frame.Timestamp);
        copy.Duration.Should().Be(frame.Duration);
        copy.KeyFrame.Should().Be(frame.KeyFrame);
        copy.Dispose();
    }

    /// <summary>无参构造出的空壳资源为 null、格式为 YUV420P，供帧池填充。</summary>
    [Fact]
    public void DefaultConstructor_ProducesEmptyShell()
    {
        var shell = new VideoFrame();

        shell.Resource.Should().BeNull();
        shell.Format.Should().Be(PixelFormat.YUV420P);
        shell.IsDisposed.Should().BeFalse();
    }

    /// <summary>Reset 先释放旧资源再填充新值，并把 IsDisposed 复位。</summary>
    [Fact]
    public void Reset_ReleasesOldResourceAndClearsDisposedFlag()
    {
        var oldResource = Resource();
        var shell = new VideoFrame();
        shell.Reset(4, 4, PixelFormat.YUV420P, oldResource, TimeSpan.Zero, TimeSpan.Zero, false);
        shell.Dispose();
        shell.IsDisposed.Should().BeTrue();

        var newResource = Resource();
        shell.Reset(8, 8, PixelFormat.BGRA32, newResource, TimeSpan.FromSeconds(1),
            TimeSpan.FromMilliseconds(16), true);

        oldResource.IsDisposed.Should().BeTrue();
        shell.IsDisposed.Should().BeFalse();
        shell.Resource.Should().BeSameAs(newResource);
        shell.Width.Should().Be(8);
        shell.Format.Should().Be(PixelFormat.BGRA32);
        shell.KeyFrame.Should().BeTrue();
        shell.AccessMode.Should().Be(FrameAccessMode.OwnedTransfer);
    }

    /// <summary>Dispose 幂等：重复调用不抛，底层资源只释放一次。</summary>
    [Fact]
    public void Dispose_CalledTwice_IsIdempotent()
    {
        var resource = Resource();
        VideoFrame frame = Frame(resource);

        frame.Dispose();
        frame.Dispose();

        frame.IsDisposed.Should().BeTrue();
        resource.RefCount.Should().Be(0);
    }

    /// <summary>Dispose 级联释放资源；仍有共享引用时底层不销毁。</summary>
    [Fact]
    public void Dispose_WithCloneOutstanding_KeepsResourceAlive()
    {
        var resource = Resource();
        VideoFrame frame = Frame(resource);
        frame.TryClone(out VideoFrame? clone);

        frame.Dispose();

        resource.RefCount.Should().Be(1);
        resource.IsDisposed.Should().BeFalse();
        clone!.IsDisposed.Should().BeFalse();
    }

    /// <summary>无资源的空壳 Dispose 不抛（消费方按 pattern matching 访问资源）。</summary>
    [Fact]
    public void Dispose_ShellWithoutResource_DoesNotThrow()
    {
        var shell = new VideoFrame();

        var act = () => shell.Dispose();

        act.Should().NotThrow();
        shell.IsDisposed.Should().BeTrue();
    }

    /// <summary>最小可释放资源实现：不支持共享也不支持拷贝。</summary>
    private sealed class PlainResource : IFrameResource
    {
        public int Width => 4;

        public int Height => 4;

        public PixelFormat Format => PixelFormat.YUV420P;

        public void Dispose()
        {
        }
    }

    /// <summary>外部原生钉扎替身：记录释放，模拟 DataOwner 寿命。</summary>
    private sealed class DisposableOwner : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    /// <summary>拷贝产物改变像素格式与尺寸的资源替身（模拟 GPU 帧回读为 BGRA32 CPU 副本）。</summary>
    private sealed class ReformattingResource : IFrameResource
    {
        public SoftwareFrameResource CopyResult { get; } =
            new(8, 6, PixelFormat.BGRA32, new Memory<byte>(new byte[8 * 6 * 4]));

        public int Width => 4;

        public int Height => 4;

        public PixelFormat Format => PixelFormat.NV12;

        public bool TryCopy(out IFrameResource? copy)
        {
            copy = CopyResult;
            return true;
        }

        public void Dispose()
        {
        }
    }
}
