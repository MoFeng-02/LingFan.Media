using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="SharedGpuSurfaceDescriptor"/> 与 <see cref="SharedGpuAdapterIdentity"/> 的有效性判据：
/// 句柄非零、尺寸为正、原生图像四字段齐备、设备标识长度匹配。
/// </summary>
/// <remarks>
/// 这些判据是跨进程共享纹理的第一道闸：判据放水会让下游拿着空句柄去创建纹理，
/// 失败点漂移到渲染线程，堆栈里再也看不到「谁给了一个坏描述符」。
/// </remarks>
public sealed class SharedGpuSurfaceDescriptorTests
{
    private static SharedGpuSurfaceDescriptor Descriptor(
        IntPtr handle = default,
        SharedGpuHandleKind kind = SharedGpuHandleKind.D3D11TextureNtHandle,
        int width = 1920,
        int height = 1080) => new()
        {
            Handle = handle == default ? (IntPtr)1 : handle,
            Kind = kind,
            Width = width,
            Height = height,
            Format = SharedGpuSurfaceFormat.B8G8R8A8UNorm,
            Version = 1,
            SyncMode = SharedGpuSyncMode.KeyedMutex,
        };

    /// <summary>句柄非零且宽高为正时有效。</summary>
    [Fact]
    public void IsValid_NonZeroHandleWithPositiveSize_ReturnsTrue()
    {
        Descriptor().IsValid.Should().BeTrue();
    }

    /// <summary>句柄为零即无效，即使尺寸合法。</summary>
    [Fact]
    public void IsValid_ZeroHandle_ReturnsFalse()
    {
        var d = Descriptor() with { Handle = IntPtr.Zero };

        d.IsValid.Should().BeFalse();
    }

    /// <summary>宽或高非正即无效。</summary>
    [Theory]
    [InlineData(0, 1080)]
    [InlineData(1920, 0)]
    [InlineData(-1920, 1080)]
    [InlineData(1920, -1080)]
    public void IsValid_NonPositiveSize_ReturnsFalse(int width, int height)
    {
        Descriptor(width: width, height: height).IsValid.Should().BeFalse();
    }

    /// <summary>IsValid 只看句柄与尺寸，不按 Kind 校验原生字段——Vulkan 句柄形态缺原生字段时仍报有效。</summary>
    [Fact]
    public void IsValid_VulkanKindWithoutNativeFields_StillReturnsTrue()
    {
        var d = Descriptor(kind: SharedGpuHandleKind.VulkanNativeImage);

        d.IsValid.Should().BeTrue();
        d.HasNativeImage.Should().BeFalse();
    }

    /// <summary>原生图像四字段（图像、设备内存、格式、布局）缺一即 HasNativeImage 为 false。</summary>
    [Theory]
    [InlineData(0, 1, 1, 1)]
    [InlineData(1, 0, 1, 1)]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, 1, 1, 0)]
    public void HasNativeImage_AnyFieldMissing_ReturnsFalse(
        int image, int memory, uint vkFormat, uint layout)
    {
        var d = Descriptor() with
        {
            NativeImage = (IntPtr)image,
            NativeDeviceMemory = (IntPtr)memory,
            NativeVkFormat = vkFormat,
            NativeImageLayout = layout,
        };

        d.HasNativeImage.Should().BeFalse();
    }

    /// <summary>四字段齐备时 HasNativeImage 为 true。</summary>
    [Fact]
    public void HasNativeImage_AllFieldsPresent_ReturnsTrue()
    {
        var d = Descriptor() with
        {
            NativeImage = (IntPtr)1,
            NativeDeviceMemory = (IntPtr)1,
            NativeVkFormat = 44,
            NativeImageLayout = 2,
        };

        d.HasNativeImage.Should().BeTrue();
    }

    /// <summary>默认值构造（全部为零值）必须无效——默认结构体不得被当作可用句柄。</summary>
    [Fact]
    public void Default_IsInvalid()
    {
        default(SharedGpuSurfaceDescriptor).IsValid.Should().BeFalse();
    }

    /// <summary>dma_buf 形态只带文件描述符与尺寸也视为有效——有效性判据不按句柄种类加码。</summary>
    [Fact]
    public void IsValid_DmaBufKindWithoutNativeImage_StillReturnsTrue()
    {
        var d = Descriptor(kind: SharedGpuHandleKind.LinuxDmaBufFd) with
        {
            MemorySize = 1920L * 1080 * 4,
            MemoryOffset = 0,
            NativeImage = IntPtr.Zero,
            NativeDeviceMemory = IntPtr.Zero,
        };

        d.IsValid.Should().BeTrue();
        d.HasNativeImage.Should().BeFalse();
    }

    /// <summary>设备标识：16 字节 UUID 才算 HasDeviceUuid，8 字节 LUID 才算 HasDeviceLuid。</summary>
    [Fact]
    public void AdapterIdentity_LengthsDecidePresence()
    {
        var identity = new SharedGpuAdapterIdentity(new byte[16], new byte[8]);

        identity.HasDeviceUuid.Should().BeTrue();
        identity.HasDeviceLuid.Should().BeTrue();
        identity.IsUnknown.Should().BeFalse();
    }

    /// <summary>长度不对的 UUID/LUID 视为未提供。</summary>
    [Theory]
    [InlineData(15, 7)]
    [InlineData(0, 0)]
    [InlineData(17, 9)]
    public void AdapterIdentity_WrongLengths_AreTreatedAsAbsent(int uuidLength, int luidLength)
    {
        var identity = new SharedGpuAdapterIdentity(new byte[uuidLength], new byte[luidLength]);

        identity.HasDeviceUuid.Should().BeFalse();
        identity.HasDeviceLuid.Should().BeFalse();
        identity.IsUnknown.Should().BeTrue();
    }

    /// <summary>Unknown 是「两个标识都没有」的静态实例。</summary>
    [Fact]
    public void AdapterIdentity_Unknown_HasNoIdentity()
    {
        SharedGpuAdapterIdentity.Unknown.IsUnknown.Should().BeTrue();
    }

    /// <summary>UUID 逐字节匹配才为真；长度不符或内容不同一律为假。</summary>
    [Fact]
    public void AdapterIdentity_MatchesDeviceUuid_ComparesBytes()
    {
        byte[] uuid = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        var identity = new SharedGpuAdapterIdentity(uuid, default);

        identity.MatchesDeviceUuid(uuid).Should().BeTrue();
        identity.MatchesDeviceUuid(uuid[..15]).Should().BeFalse();
        identity.MatchesDeviceUuid([.. uuid[..15], (byte)17]).Should().BeFalse();
    }

    /// <summary>未提供 UUID 时任何候选都不匹配（不因「两者都空」而误判同设备）。</summary>
    [Fact]
    public void AdapterIdentity_WithoutUuid_NeverMatches()
    {
        var identity = new SharedGpuAdapterIdentity(default, new byte[8]);

        identity.MatchesDeviceUuid(new byte[16]).Should().BeFalse();
    }

    /// <summary>LUID 同理按 8 字节比较。</summary>
    [Fact]
    public void AdapterIdentity_MatchesDeviceLuid_ComparesBytes()
    {
        byte[] luid = [1, 2, 3, 4, 5, 6, 7, 8];
        var identity = new SharedGpuAdapterIdentity(default, luid);

        identity.MatchesDeviceLuid(luid).Should().BeTrue();
        identity.MatchesDeviceLuid([1, 2, 3, 4, 5, 6, 7, 9]).Should().BeFalse();
        identity.MatchesDeviceLuid([1, 2, 3]).Should().BeFalse();
    }

    /// <summary>同步信号量对：两个句柄都非零才有效。</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void SemaphorePair_AnyHandleZero_IsInvalid(int wait, int signal)
    {
        var pair = new SharedGpuSemaphorePair((IntPtr)wait, (IntPtr)signal,
            SharedGpuSemaphoreKind.VulkanOpaqueNtHandle);

        pair.IsValid.Should().BeFalse();
    }

    /// <summary>两个句柄都非零时有效。</summary>
    [Fact]
    public void SemaphorePair_BothHandlesPresent_IsValid()
    {
        var pair = new SharedGpuSemaphorePair((IntPtr)1, (IntPtr)2,
            SharedGpuSemaphoreKind.VulkanOpaqueNtHandle);

        pair.IsValid.Should().BeTrue();
    }

    /// <summary>Metal 时间线信号量对携带等待/发信值时进入时间线提交路径。</summary>
    [Fact]
    public void SemaphorePair_MetalTimelineValues_IsTimeline()
    {
        var pair = new SharedGpuSemaphorePair((IntPtr)11, (IntPtr)12,
            SharedGpuSemaphoreKind.MetalSharedEvent, WaitValue: 7, SignalValue: 9);

        pair.IsValid.Should().BeTrue();
        pair.IsTimeline.Should().BeTrue();
        pair.WaitValue.Should().Be(7UL);
        pair.SignalValue.Should().Be(9UL);
    }

    /// <summary>未携带时间线值的既有二进制信号量对保持非时间线语义。</summary>
    [Fact]
    public void SemaphorePair_WithoutTimelineValues_IsNotTimeline()
    {
        var pair = new SharedGpuSemaphorePair((IntPtr)11, (IntPtr)12,
            SharedGpuSemaphoreKind.VulkanOpaqueNtHandle);

        pair.IsTimeline.Should().BeFalse();
        pair.WaitValue.Should().Be(0UL);
        pair.SignalValue.Should().Be(0UL);
    }
}
