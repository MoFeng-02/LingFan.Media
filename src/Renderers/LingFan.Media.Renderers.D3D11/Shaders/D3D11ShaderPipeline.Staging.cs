using System.Buffers;
using Vortice.D3DCompiler;

namespace LingFan.Media.Renderers.D3D11.Shaders;

// D3D11ShaderPipeline 的 GPU 中转纹理段（EnsureGpuStagingTexture/ReleaseGpuStagingTexture），部分类，由 D3D11ShaderPipeline.cs 按职责拆分，编译期等价。
internal sealed partial class D3D11ShaderPipeline
{
    private void EnsureGpuStagingTexture(int width, int height, Format format)
    {
        if (_gpuCachedWidth == width && _gpuCachedHeight == height && _gpuStagingTexture is not null
            && _gpuCachedFormat == format)
            return;

        _gpuStagingTexture?.Dispose();

        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1u,
            ArraySize = 1u,
            Format = format, // 与源表面一致（NV12 / P010），CopySubresourceRegion 要求同格式
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        _gpuStagingTexture = _device.CreateTexture2D(desc);
        _gpuCachedWidth = width;
        _gpuCachedHeight = height;
        _gpuCachedFormat = format;
    }

    private void ReleaseGpuStagingTexture()
    {
        _gpuStagingTexture?.Dispose();
        _gpuStagingTexture = null;
        _gpuCachedWidth = 0;
        _gpuCachedHeight = 0;
        _gpuCachedFormat = default;
    }
}
