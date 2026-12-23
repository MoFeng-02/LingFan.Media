namespace LingFan.Media.Renderers.D3D11.Shaders;

// D3D11ShaderPipeline 的 GPU 纹理呈现职责段。软帧 Present 与着色器/纹理管理在主文件及
// Textures 段；本段为 GPU 源纹理的两条呈现路径，全部同步 GPU 提交
// （调用方持 D3D11Renderer._gate 锁），无 I/O。
internal sealed partial class D3D11ShaderPipeline
{
    /// <summary>
    /// 用 Shader 路径呈现 GPU 纹理到渲染目标。
    /// </summary>
    /// <remarks>
    /// <para>DXVA 纹理通常无 SRV 绑定，先把选中的切片复制到可采样的同格式 GPU 纹理。</para>
    /// <para>亮度与交错色度通过分平面 SRV 采样，由现有着色器完成缩放和 YUV 转 RGB。</para>
    /// <para>像素始终留在显存内，无 CPU 回读或重新上传。</para>
    /// <para>调用方持锁；本方法同步 GPU 提交，无 I/O。</para>
    /// </remarks>
    /// <param name="srcTexture">源 GPU 纹理（硬解输出，须持锁访问）。</param>
    /// <param name="subresourceIndex">源纹理数组切片索引（D3D11VA 纹理数组；单切片为 0）。</param>
    /// <param name="srcWidth">源纹理宽度（像素）。</param>
    /// <param name="srcHeight">源纹理高度（像素）。</param>
    /// <param name="rtv">渲染目标视图。</param>
    /// <param name="targetWidth">渲染目标宽度（像素）。</param>
    /// <param name="targetHeight">渲染目标高度（像素）。</param>
    /// <param name="mode">宽高比模式（拉伸/等比留边等）。</param>
    /// <param name="flipY">是否在采样时翻转 UV.y。共享纹理经 Avalonia Composition 导入时，
    /// 合成器按 OpenGL 风格（原点在左下）采样，需在写入共享纹理时预翻转；默认 false。</param>
    internal void PresentFromGpuTexture(
        ID3D11Texture2D srcTexture, int subresourceIndex,
        int srcWidth, int srcHeight,
        ID3D11RenderTargetView rtv, int targetWidth, int targetHeight, AspectRatioMode mode, bool flipY = false)
    {
        ArgumentNullException.ThrowIfNull(srcTexture);
        ArgumentNullException.ThrowIfNull(rtv);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Format sourceFormat = srcTexture.Description.Format;
        if (sourceFormat is not (Format.NV12 or Format.P010))
            throw new NotSupportedException($"D3D11 GPU 半平面呈现仅支持 NV12/P010，实际为 {sourceFormat}。");

        EnsureShaders();
        EnsureGpuSamplingTexture(srcWidth, srcHeight, sourceFormat);

        _context.CopySubresourceRegion(
            _gpuSamplingTexture!, 0u, 0u, 0u, 0u,
            srcTexture, (uint)subresourceIndex, null);

        // 分平面视图采样 NV12/P010；10-bit 样本位于 16 位值高位，归一化语义与软件帧一致。
        _context.OMSetRenderTargets(rtv, null!);
        // 按 ScaleMode 计算目标视口矩形（top-left 原点）；GPU 纹理路径同样受宽高比约束
        ComputeScaleRects(srcWidth, srcHeight, targetWidth, targetHeight, mode,
            out int vx, out int vy, out int vw, out int vh);
        _context.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 1));
        _context.RSSetViewport(vx, vy, vw, vh, 0f, 1f);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null!);
        _context.VSSetShader(_vs!);
        _context.PSSetShader(flipY ? _psNv12Flip! : _psNv12!);
        _context.PSSetSampler(0, _sampler!);
        _context.PSSetShaderResource(0, _gpuPlaneSrvs[0]!);
        _context.PSSetShaderResource(1, _gpuPlaneSrvs[1]!);

        _context.Draw(3, 0);

        _context.PSSetShaderResource(0, null!);
        _context.PSSetShaderResource(1, null!);
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null!);
    }

    /// <summary>
    /// 用 Shader 路径呈现 BGRA/RGBA GPU 纹理到渲染目标（尺寸不符窗口时 GPU 缩放）。
    /// </summary>
    /// <remarks>
    /// <para>与 NV12/P010 路径不同：BGRA/RGBA 中转纹理可用单个 SRV 采样，无需分平面视图。
    /// 路径：</para>
    /// <para>1. <c>CopySubresourceRegion</c> 从源 GPU 纹理拷贝到缓存的中间 BGRA/RGBA 纹理（GPU->GPU，零 CPU 往返）</para>
    /// <para>2. 复用 <c>PSRgb</c> + 平面0 SRV 采样呈现（双线性缩放 + 任意尺寸）</para>
    /// <para>用于 D3D11Renderer 在 <c>case IGpuTextureResource</c> 中 BGRA/RGBA 且尺寸不等于渲染目标时。
    /// 帧尺寸逐帧可变，源分辨率不等于窗口尺寸属正常缩放场景，不应视为错误。</para>
    /// <para>调用方持锁；本方法同步 GPU 提交，无 I/O。</para>
    /// </remarks>
    /// <param name="srcTexture">源 GPU 纹理（硬解输出，须持锁访问）。</param>
    /// <param name="subresourceIndex">源纹理数组切片索引（D3D11VA 纹理数组；单切片为 0）。</param>
    /// <param name="srcWidth">源纹理宽度（像素）。</param>
    /// <param name="srcHeight">源纹理高度（像素）。</param>
    /// <param name="srcFormat">源像素格式（BGRA32/RGBA32）。</param>
    /// <param name="rtv">渲染目标视图。</param>
    /// <param name="targetWidth">渲染目标宽度（像素）。</param>
    /// <param name="targetHeight">渲染目标高度（像素）。</param>
    /// <param name="mode">宽高比模式（拉伸/等比留边等）。</param>
    /// <param name="flipY">是否在采样时翻转 UV.y。共享纹理经 Avalonia Composition 导入时，
    /// 合成器按 OpenGL 风格（原点在左下）采样，需在写入共享纹理时预翻转；默认 false。</param>
    internal void PresentFromBgraGpuTexture(
        ID3D11Texture2D srcTexture, int subresourceIndex,
        int srcWidth, int srcHeight, PixelFormat srcFormat,
        ID3D11RenderTargetView rtv, int targetWidth, int targetHeight, AspectRatioMode mode, bool flipY = false)
    {
        ArgumentNullException.ThrowIfNull(srcTexture);
        ArgumentNullException.ThrowIfNull(rtv);
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureShaders();
        // 缓存与源格式一致的中间纹理 + SRV（尺寸/格式变化才重建）
        EnsureFrameTextures(srcWidth, srcHeight, srcFormat);

        // GPU->GPU 拷贝（确保格式一致：源 BGRA/RGBA -> 缓存同格式纹理，CopySubresourceRegion 要求格式相同）
        _context.CopySubresourceRegion(
            _planeTextures[0]!, 0u, 0u, 0u, 0u,
            srcTexture, (uint)subresourceIndex, null);
        RegenerateMips(); // 重建 mip 链 -> 硬件自动 LOD 三线性缩小，消摩尔纹

        // 复用 PSRgb + 平面0 SRV 采样缩放（Composition 共享纹理路径使用 Flip 变体预翻转 Y）
        _context.OMSetRenderTargets(rtv, null!);
        // 按 ScaleMode 计算目标视口矩形（top-left 原点）；GPU 纹理路径同样受宽高比约束
        ComputeScaleRects(srcWidth, srcHeight, targetWidth, targetHeight, mode,
            out int vx, out int vy, out int vw, out int vh);
        _context.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 1));
        _context.RSSetViewport(vx, vy, vw, vh, 0f, 1f);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null!);
        _context.VSSetShader(_vs!);
        _context.PSSetShader(flipY ? _psRgbFlip! : _psRgb!);
        _context.PSSetSampler(0, _sampler!);
        _context.PSSetShaderResource(0, _planeSrvs[0]!);

        _context.Draw(3, 0);

        _context.PSSetShaderResource(0, null!);
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null!);
    }
}