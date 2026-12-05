using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Abstractions.Tests;

/// <summary>
/// <see cref="SharedGpuSourcePolicy"/> 的全局选型状态：未设置时为 null，设置后可读回，可清空。
/// </summary>
/// <remarks>
/// 该策略是进程级静态状态，用例必须自行复位——否则污染后续用例，
/// 表现为「单独跑绿、全量跑红」的间歇失败。
/// </remarks>
public sealed class SharedGpuSourcePolicyTests : IDisposable
{
    /// <summary>每个用例结束后把全局状态复位为「未设置」。</summary>
    public void Dispose() => SharedGpuSourcePolicy.PreferredKind = null;

    /// <summary>初始状态为未设置（null = 不干预）。</summary>
    [Fact]
    public void PreferredKind_InitiallyNull()
    {
        SharedGpuSourcePolicy.PreferredKind = null;

        SharedGpuSourcePolicy.PreferredKind.Should().BeNull();
    }

    /// <summary>写入后可原样读回。</summary>
    [Theory]
    [InlineData(SharedGpuHandleKind.D3D11TextureNtHandle)]
    [InlineData(SharedGpuHandleKind.VulkanOpaqueNtHandle)]
    [InlineData(SharedGpuHandleKind.AndroidHardwareBuffer)]
    [InlineData(SharedGpuHandleKind.GlTexture)]
    public void PreferredKind_SetAndRead_ReturnsSameValue(SharedGpuHandleKind kind)
    {
        SharedGpuSourcePolicy.PreferredKind = kind;

        SharedGpuSourcePolicy.PreferredKind.Should().Be(kind);
    }

    /// <summary>赋 null 清除偏好，回到不干预。</summary>
    [Fact]
    public void PreferredKind_SetThenClear_ReturnsNull()
    {
        SharedGpuSourcePolicy.PreferredKind = SharedGpuHandleKind.IOSurfaceRef;
        SharedGpuSourcePolicy.PreferredKind.Should().NotBeNull();

        SharedGpuSourcePolicy.PreferredKind = null;

        SharedGpuSourcePolicy.PreferredKind.Should().BeNull();
    }

    /// <summary>重复覆盖以最后一次写入为准。</summary>
    [Fact]
    public void PreferredKind_Overwritten_KeepsLastValue()
    {
        SharedGpuSourcePolicy.PreferredKind = SharedGpuHandleKind.GlTexture;
        SharedGpuSourcePolicy.PreferredKind = SharedGpuHandleKind.VulkanNativeImage;

        SharedGpuSourcePolicy.PreferredKind.Should().Be(SharedGpuHandleKind.VulkanNativeImage);
    }
}
