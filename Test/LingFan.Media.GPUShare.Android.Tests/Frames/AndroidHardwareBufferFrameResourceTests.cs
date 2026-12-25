using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;

namespace LingFan.Media.GPUShare.Android.Tests.Frames;

// 引用计数契约：创建持有一份引用；共享期间 Dispose 不释放底层；最后 Release 才释放，
// 之后 TryRetain 与 Release 均被拒绝。零句柄不触发原生释放，只验证托管共享语义。
public class AndroidHardwareBufferFrameResourceTests
{
    private static AndroidHardwareBufferFrameResource Create() =>
        new(IntPtr.Zero, 2, 2, PixelFormat.RGBA32);

    [Fact]
    public void Dispose_WithOutstandingRetain_KeepsResourceAliveUntilLastRelease()
    {
        var resource = Create();
        resource.TryRetain().Should().BeTrue();

        resource.Dispose();

        resource.IsDisposed.Should().BeFalse();
        resource.Release().Should().BeTrue();
        resource.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void AfterLastRelease_TryRetainAndReleaseAreRejected()
    {
        var resource = Create();

        resource.Release().Should().BeTrue();
        resource.IsDisposed.Should().BeTrue();
        resource.TryRetain().Should().BeFalse();
        resource.Release().Should().BeFalse();
        resource.Dispose();
        resource.IsDisposed.Should().BeTrue();
    }

    [Fact]
    public void MultipleRetains_RequireMatchingReleasesBeforeDisposal()
    {
        var resource = Create();

        resource.TryRetain().Should().BeTrue();
        resource.TryRetain().Should().BeTrue();
        resource.Dispose();
        resource.Release().Should().BeTrue();
        resource.IsDisposed.Should().BeFalse();
        resource.Release().Should().BeTrue();
        resource.IsDisposed.Should().BeTrue();
    }

    [Theory]
    [InlineData(PixelFormat.BGRA32)]
    [InlineData(PixelFormat.NV12)]
    public void TryCopy_WithoutDeterministicRgbaLayout_ReturnsFalse(PixelFormat format)
    {
        using var resource = new AndroidHardwareBufferFrameResource(IntPtr.Zero, 2, 2, format);

        resource.TryCopy(out IFrameResource? copy).Should().BeFalse();
        copy.Should().BeNull();
    }

    [Fact]
    public void TryCopy_AfterRelease_ReturnsFalse()
    {
        var resource = Create();
        resource.Dispose();

        resource.TryCopy(out IFrameResource? copy).Should().BeFalse();
        copy.Should().BeNull();
    }
}
