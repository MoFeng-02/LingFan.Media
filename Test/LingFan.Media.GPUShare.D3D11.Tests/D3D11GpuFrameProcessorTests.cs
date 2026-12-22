using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.D3D11;
using NSubstitute;

namespace LingFan.Media.GPUShare.D3D11.Tests;

public sealed class D3D11GpuFrameProcessorTests
{
    private static D3D11GpuStageDescriptor ValidDescriptor()
    {
        return new D3D11GpuStageDescriptor("// shader source is only compiled after the device check", "CSMain");
    }

    [Fact]
    public void Descriptor_defaults_use_8x8_groups_and_cs_5_0()
    {
        var descriptor = new D3D11GpuStageDescriptor("source", "CSMain");

        descriptor.Profile.Should().Be("cs_5_0");
        descriptor.ThreadGroupX.Should().Be(8);
        descriptor.ThreadGroupY.Should().Be(8);
    }

    [Fact]
    public void TryCreate_rejects_null_context_without_throwing()
    {
        bool created = D3D11GpuFrameProcessor.TryCreate(null!, ValidDescriptor(), out D3D11GpuFrameProcessor? processor, out string? error);

        created.Should().BeFalse();
        processor.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryCreate_rejects_null_descriptor_without_throwing()
    {
        IGpuDeviceContext context = Substitute.For<IGpuDeviceContext>();

        bool created = D3D11GpuFrameProcessor.TryCreate(context, null!, out D3D11GpuFrameProcessor? processor, out string? error);

        created.Should().BeFalse();
        processor.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryCreate_rejects_uninitialized_d3d11_context()
    {
        IGpuDeviceContext context = Substitute.For<IGpuDeviceContext>();
        context.ApiType.Returns(GPUApiType.D3D11);
        context.DeviceHandle.Returns(IntPtr.Zero);
        context.ContextHandle.Returns(IntPtr.Zero);

        bool created = D3D11GpuFrameProcessor.TryCreate(context, ValidDescriptor(), out D3D11GpuFrameProcessor? processor, out string? error);

        created.Should().BeFalse();
        processor.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryCreate_rejects_non_d3d11_context()
    {
        IGpuDeviceContext context = Substitute.For<IGpuDeviceContext>();
        context.ApiType.Returns(GPUApiType.Vulkan);
        context.DeviceHandle.Returns(new IntPtr(1));
        context.ContextHandle.Returns(new IntPtr(1));

        bool created = D3D11GpuFrameProcessor.TryCreate(context, ValidDescriptor(), out D3D11GpuFrameProcessor? processor, out string? error);

        created.Should().BeFalse();
        processor.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("", "CSMain")]
    [InlineData("source", "")]
    [InlineData("source", "   ")]
    public void TryCreate_rejects_incomplete_stage_descriptor(string source, string entryPoint)
    {
        IGpuDeviceContext context = Substitute.For<IGpuDeviceContext>();

        bool created = D3D11GpuFrameProcessor.TryCreate(context, new D3D11GpuStageDescriptor(source, entryPoint),
            out D3D11GpuFrameProcessor? processor, out string? error);

        created.Should().BeFalse();
        processor.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(8, 0)]
    [InlineData(-1, 8)]
    public void TryCreate_rejects_non_positive_thread_group(int threadGroupX, int threadGroupY)
    {
        IGpuDeviceContext context = Substitute.For<IGpuDeviceContext>();
        var descriptor = new D3D11GpuStageDescriptor("source", "CSMain")
        {
            ThreadGroupX = threadGroupX,
            ThreadGroupY = threadGroupY,
        };

        bool created = D3D11GpuFrameProcessor.TryCreate(context, descriptor, out D3D11GpuFrameProcessor? processor, out string? error);

        created.Should().BeFalse();
        processor.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace();
    }
}
