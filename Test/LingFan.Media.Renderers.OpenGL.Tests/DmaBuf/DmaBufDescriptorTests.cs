using AwesomeAssertions;
using LingFan.Media.Abstractions;

namespace LingFan.Media.Renderers.OpenGL.Tests.DmaBuf;

/// <summary>dma_buf 描述符的所有权与布局契约测试。</summary>
public sealed class DmaBufDescriptorTests
{
    [Fact]
    public void GetUniqueSourceFds_ComposedPlanes_ReturnsEachFdOnce()
    {
        var source = new GpuFrameImportSource
        {
            Kind = GpuFrameImportKind.LinuxDmaBufFd,
            Handle = 42,
            PlaneFds = [42, 42],
        };

        OpenGLGpuFrameProducer.GetUniqueSourceFds(source).Should().Equal(42);
    }

    [Fact]
    public void GetUniqueSourceFds_DistinctObjectsAndInvalidValues_PreservesValidUniqueFds()
    {
        var source = new GpuFrameImportSource
        {
            Kind = GpuFrameImportKind.LinuxDmaBufFd,
            Handle = 42,
            PlaneFds = [42, 43, -1, 43],
        };

        OpenGLGpuFrameProducer.GetUniqueSourceFds(source).Should().Equal(42, 43);
    }
}
