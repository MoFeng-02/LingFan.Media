using AwesomeAssertions;
using LingFan.Media.Abstractions;
using NSubstitute;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="SoftwareFrameResource"/> 的引用计数与所有权语义：Retain 加一、Release 减一、
/// 归零才释放底层、最后释放续体只触发一次。
/// </summary>
/// <remarks>
/// 引用计数错一位的表现不是崩溃而是泄漏或提前释放——两者都不会在正常播放里立刻显形。
/// 用例因此逐条断言计数与释放标志，而不是只看「没抛异常」。
/// </remarks>
public sealed class SoftwareFrameResourceTests
{
    private static SoftwareFrameResource Resource() =>
        new(4, 4, PixelFormat.YUV420P, new byte[64]);

    /// <summary>新建资源的引用计数为 1（创建者持有）。</summary>
    [Fact]
    public void NewResource_RefCountIsOne()
    {
        SoftwareFrameResource r = Resource();

        r.RefCount.Should().Be(1);
        r.IsDisposed.Should().BeFalse();
    }

    /// <summary>TryRetain 成功后计数加一，且未释放。</summary>
    [Fact]
    public void TryRetain_IncrementsCount()
    {
        SoftwareFrameResource r = Resource();

        r.TryRetain().Should().BeTrue();

        r.RefCount.Should().Be(2);
        r.IsDisposed.Should().BeFalse();
    }

    /// <summary>Release 在计数大于 1 时只减一，底层资源仍可用。</summary>
    [Fact]
    public void Release_WhileShared_DoesNotDispose()
    {
        SoftwareFrameResource r = Resource();
        r.TryRetain();

        r.Release().Should().BeTrue();

        r.RefCount.Should().Be(1);
        r.IsDisposed.Should().BeFalse();
    }

    /// <summary>计数归零后 IsDisposed 为 true，且再次 Release 返回 false（不虚报成功）。</summary>
    [Fact]
    public void Release_LastReference_DisposesAndFurtherReleaseFails()
    {
        SoftwareFrameResource r = Resource();

        r.Release().Should().BeTrue();

        r.RefCount.Should().Be(0);
        r.IsDisposed.Should().BeTrue();
        r.Release().Should().BeFalse();
    }

    /// <summary>已释放后 TryRetain 返回 false，不得把计数从 0 拉回。</summary>
    [Fact]
    public void TryRetain_AfterDisposed_ReturnsFalse()
    {
        SoftwareFrameResource r = Resource();
        r.Release();

        r.TryRetain().Should().BeFalse();

        r.RefCount.Should().Be(0);
    }

    /// <summary>Dispose 等价于释放创建者那份引用，不是无条件销毁：仍有共享引用时底层存活。</summary>
    [Fact]
    public void Dispose_WithOutstandingRetain_KeepsResourceAlive()
    {
        SoftwareFrameResource r = Resource();
        r.TryRetain();

        r.Dispose();

        r.RefCount.Should().Be(1);
        r.IsDisposed.Should().BeFalse();
    }

    /// <summary>最后释放续体在计数归零时触发一次；提前多次 Release 不应重复触发。</summary>
    [Fact]
    public void SetLastReleaseCallback_FiresOnlyOnFinalRelease()
    {
        SoftwareFrameResource r = Resource();
        r.TryRetain();
        int fired = 0;
        r.SetLastReleaseCallback(() => fired++);

        r.Release();
        fired.Should().Be(0);

        r.Release();
        fired.Should().Be(1);
    }

    /// <summary>零拷贝构造：stride 非正时拒绝，参数名指向 stride。</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Constructor_NonPositiveStride_Throws(int stride)
    {
        var act = () => new SoftwareFrameResource(4, 4, PixelFormat.YUV420P,
            new byte[64], stride, Substitute.For<IDisposable>());

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("stride");
    }

    /// <summary>零拷贝构造：所有者必须显式给出（null 不得被当作「无主内存」放过）。</summary>
    [Fact]
    public void Constructor_NullOwner_Throws()
    {
        var act = () => new SoftwareFrameResource(4, 4, PixelFormat.YUV420P,
            new byte[64], 16, null!);

        act.Should().Throw<ArgumentNullException>().WithParameterName("dataOwner");
    }

    /// <summary>零拷贝所有者在计数归零时被释放一次（原生引用计数减一）。</summary>
    [Fact]
    public void Dispose_ZeroCopyOwner_IsDisposedOnce()
    {
        IDisposable owner = Substitute.For<IDisposable>();
        var r = new SoftwareFrameResource(4, 4, PixelFormat.YUV420P, new byte[64], 16, owner);

        r.Dispose();

        owner.Received(1).Dispose();
    }

    /// <summary>外部提供的内存（非 ArrayPool 路径）在 Dispose 时不归还池，但计数照常归零。</summary>
    [Fact]
    public void Dispose_ExternalMemory_StillZeroesCount()
    {
        byte[] buffer = new byte[64];
        var r = new SoftwareFrameResource(4, 4, PixelFormat.YUV420P, buffer);

        r.Dispose();

        r.RefCount.Should().Be(0);
        buffer.Length.Should().Be(64);
    }

    /// <summary>TryCopy 产物独立拥有内存：源数据被拷贝而非共享，改副本不影响源。</summary>
    [Fact]
    public void TryCopy_ProducesIndependentBuffer()
    {
        byte[] source = new byte[64];
        source[0] = 7;
        var r = new SoftwareFrameResource(4, 4, PixelFormat.YUV420P, source);

        r.TryCopy(out IFrameResource? copy).Should().BeTrue();
        var copied = (SoftwareFrameResource)copy!;
        copied.Data.Span[0] = 9;

        source[0].Should().Be(7);
        copied.Width.Should().Be(4);
        copied.Height.Should().Be(4);
        copied.Format.Should().Be(PixelFormat.YUV420P);
        copied.RefCount.Should().Be(1);
    }

    /// <summary>借用资源提供隔离的只读数据视图，释放借用资源不会释放源资源。</summary>
    [Fact]
    public void BorrowedView_ReturnsIsolatedSoftwareViewWithoutOwningSource()
    {
        var r = Resource();
        r.Data.Span[0] = 7;

        var borrowed = r.CreateBorrowedView();

        borrowed.Should().BeAssignableTo<ISoftwareFrameResource>();
        borrowed.Should().NotBeOfType<SoftwareFrameResource>();
        borrowed.ReadOnlyData.Span[0].Should().Be(7);
        borrowed.ReadOnlyData.Length.Should().Be(r.Data.Length);
        borrowed.Dispose();
        r.IsDisposed.Should().BeFalse();
    }

    /// <summary>借用视图的颜色和行跨度读取保持源值。</summary>
    [Fact]
    public void BorrowedView_PreservesMetadataWithoutChangingSource()
    {
        var r = Resource();
        r.Stride = 8;
        r.SetColorInfo(new VideoColorInfo(ColorStandard.Bt709, ColorRange.Limited, ColorTransfer.SdrVideo));

        var borrowed = r.CreateBorrowedView();

        borrowed.Stride.Should().Be(8);
        borrowed.ColorInfo.Should().Be(r.ColorInfo);
    }

    /// <summary>已释放的资源不提供拷贝（返回 false，copy 为 null）。</summary>
    [Fact]
    public void TryCopy_AfterDisposed_ReturnsFalse()
    {
        SoftwareFrameResource r = Resource();
        r.Dispose();

        r.TryCopy(out IFrameResource? copy).Should().BeFalse();

        copy.Should().BeNull();
    }
}
