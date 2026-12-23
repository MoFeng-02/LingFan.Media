namespace LingFan.Media.Renderers.D3D11.Shaders;

// D3D11ShaderPipeline 的半平面 GPU 中转纹理职责段。源切片在显存内复制，
// 再通过亮度与色度平面的 SRV 交给着色器，不发生 CPU 回读。
internal sealed partial class D3D11ShaderPipeline
{
    /// <summary>确保同格式 GPU 中转纹理及分平面 SRV 匹配当前帧。</summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">源纹理格式（NV12 或 P010）。</param>
    private void EnsureGpuSamplingTexture(int width, int height, Format format)
    {
        if (_gpuCachedWidth == width && _gpuCachedHeight == height && _gpuSamplingTexture is not null
            && _gpuCachedFormat == format)
            return;

        ReleaseGpuSamplingTexture();

        _gpuSamplingTexture = _device.CreateTexture2D(
            CreateGpuSamplingTextureDescription(width, height, format));

        bool tenBit = format == Format.P010;
        _gpuPlaneSrvs[0] = CreateGpuPlaneView(0u, tenBit ? Format.R16_UNorm : Format.R8_UNorm);
        _gpuPlaneSrvs[1] = CreateGpuPlaneView(1u, tenBit ? Format.R16G16_UNorm : Format.R8G8_UNorm);
        _gpuCachedWidth = width;
        _gpuCachedHeight = height;
        _gpuCachedFormat = format;
    }

    /// <summary>创建仅供显存内复制与采样的同格式纹理描述。</summary>
    /// <param name="width">帧宽度（像素）。</param>
    /// <param name="height">帧高度（像素）。</param>
    /// <param name="format">NV12 或 P010 格式。</param>
    /// <returns>无 CPU 访问、带着色器资源绑定的纹理描述。</returns>
    internal static Texture2DDescription CreateGpuSamplingTextureDescription(
        int width, int height, Format format) => new()
    {
        Width = (uint)width,
        Height = (uint)height,
        MipLevels = 1u,
        ArraySize = 1u,
        Format = format,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Default,
        BindFlags = BindFlags.ShaderResource,
        CPUAccessFlags = CpuAccessFlags.None,
        MiscFlags = ResourceOptionFlags.None,
    };

    /// <summary>创建 NV12 或 P010 的单个平面视图。</summary>
    /// <param name="planeSlice">平面索引：0 为亮度，1 为交错色度。</param>
    /// <param name="format">该平面的等价格式。</param>
    /// <returns>覆盖基础 mip 的纹理平面 SRV。</returns>
    private ID3D11ShaderResourceView CreateGpuPlaneView(uint planeSlice, Format format)
    {
        var desc = new ShaderResourceViewDescription1
        {
            Format = format,
            ViewDimension = ShaderResourceViewDimension.Texture2D,
            Texture2D = new Texture2DShaderResourceView1
            {
                MostDetailedMip = 0u,
                MipLevels = 1u,
                PlaneSlice = planeSlice,
            },
        };
        using ID3D11Device3 device3 = _device.QueryInterface<ID3D11Device3>();
        return device3.CreateShaderResourceView1(_gpuSamplingTexture!, desc);
    }

    /// <summary>释放 GPU 中转纹理及其平面视图。</summary>
    private void ReleaseGpuSamplingTexture()
    {
        for (int i = 0; i < _gpuPlaneSrvs.Length; i++)
        {
            _gpuPlaneSrvs[i]?.Dispose();
            _gpuPlaneSrvs[i] = null;
        }
        _gpuSamplingTexture?.Dispose();
        _gpuSamplingTexture = null;
        _gpuCachedWidth = 0;
        _gpuCachedHeight = 0;
        _gpuCachedFormat = default;
    }
}
