using LingFan.Media.Renderers.D3D11.Shaders;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LingFan.Media.Renderers.D3D11.Tests.Shaders;

/// <summary>硬解半平面帧的 GPU 中转纹理契约测试。</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class GpuSamplingTextureDescriptionTests
{
    [Theory]
    [InlineData(Format.NV12)]
    [InlineData(Format.P010)]
    public void Description_KeepsPixelsOnGpu(Format format)
    {
        var description = D3D11ShaderPipeline.CreateGpuSamplingTextureDescription(1920, 1080, format);

        description.Format.Should().Be(format);
        description.Usage.Should().Be(ResourceUsage.Default);
        description.CPUAccessFlags.Should().Be(CpuAccessFlags.None);
        description.BindFlags.Should().Be(BindFlags.ShaderResource);
        description.MiscFlags.Should().Be(ResourceOptionFlags.None);
    }

    [Fact]
    public void Description_PreservesDimensionsAndSingleSlice()
    {
        var description = D3D11ShaderPipeline.CreateGpuSamplingTextureDescription(3840, 2160, Format.P010);

        description.Width.Should().Be(3840u);
        description.Height.Should().Be(2160u);
        description.ArraySize.Should().Be(1u);
        description.MipLevels.Should().Be(1u);
        description.SampleDescription.Count.Should().Be(1u);
        description.SampleDescription.Quality.Should().Be(0u);
    }
}
