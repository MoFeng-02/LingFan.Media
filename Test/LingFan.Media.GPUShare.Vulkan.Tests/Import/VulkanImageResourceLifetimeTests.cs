using AwesomeAssertions;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.Shared;
using LingFan.Media.Renderers.Vulkan;

namespace LingFan.Media.GPUShare.Vulkan.Tests.Import;

/// <summary>Vulkan 图像引用与设备租约的释放顺序测试，不调用原生 GPU API。</summary>
public sealed class VulkanImageResourceLifetimeTests
{
    /// <summary>克隆帧存活时，工厂和原始帧都已释放也不能提前销毁设备。</summary>
    [Fact]
    public void Clone_OutlivingFactoryAndOriginal_DefersDeviceDestruction()
    {
        var releaseCount = 0;
        var lifetime = new SharedResourceLifetime(() => releaseCount++);
        var original = new VulkanImageResource(lifetime, default, default, default, 1, 1, PixelFormat.BGRA32);
        original.TryRetain().Should().BeTrue();

        lifetime.Release();
        original.Dispose();
        releaseCount.Should().Be(0);

        original.Release().Should().BeTrue();
        releaseCount.Should().Be(1);
        original.Dispose();
        releaseCount.Should().Be(1);
    }
}
