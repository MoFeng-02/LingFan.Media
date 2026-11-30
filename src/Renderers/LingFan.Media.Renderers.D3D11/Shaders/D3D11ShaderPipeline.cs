using System.Buffers;
using Vortice.D3DCompiler;

namespace LingFan.Media.Renderers.D3D11.Shaders;

/// <summary>
/// D3D11 Shader 渲染管线：GPU 缩放 + YUV->RGB 转换。
/// </summary>
/// <remarks>
/// <para><b>职责</b>：帧尺寸 不等于 BackBuffer 尺寸（GPU 双线性缩放）或 YUV 像素格式
/// （YUV420P/YUV422P/YUV444P/NV12/NV21）时，走全屏三角形 + PixelShader 采样呈现；
/// 替代 CopyResource 尺寸一致限制。</para>
/// <para><b>设计（相对示例的简化，均有依据）</b>：</para>
/// <list type="bullet">
/// <item>VS 用 <c>SV_VertexID</c> 生成全屏三角形 -> 无需 InputLayout / VertexBuffer（少 2 个 COM 对象、零顶点上传）。</item>
/// <item>RGBA32 直接建 <c>R8G8B8A8_UNorm</c> 纹理由 GPU 采样 -> 消除 CPU R/B 通道交换循环。</item>
/// <item>YUV 每平面一个 <c>R8_UNorm</c>/<c>R8G8_UNorm</c> 纹理 + SRV，PS 内 BT.601 全范围矩阵
/// （系数 1.402 / -0.344136 / -0.714136 / 1.772，与 SkiaVideoPresenter CPU 转换路径完全一致，双路径色彩不漂移）。</item>
/// <item>HLSL 运行时编译经 Vortice.D3DCompiler -> 系统 <c>d3dcompiler_47.dll</c> 原生 P/Invoke：
/// 无反射、无 .NET 动态代码生成，NativeAOT 兼容（动态部分发生在原生编译器内）。</item>
/// </list>
/// <para><b>异步策略</b>：全部同步（native 分类）——Shader 编译与 GPU 提交均为同步原生调用，无 I/O await；
/// 包 <c>async</c>/<c>Task.Run</c> 即伪异步，禁止。</para>
/// <para><b>线程安全</b>：所有方法由 <see cref="D3D11Renderer"/> 在其 <c>_gate</c> 锁内调用，本类不再加锁。</para>
/// <para><b>资源所有权</b>：设备/上下文由工厂持有（不 Dispose）；Shader/Sampler/帧纹理由本类持有，<see cref="Dispose"/> 释放。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射，pattern matching。</para>
/// </remarks>
internal sealed partial class D3D11ShaderPipeline : IDisposable
{
    // HLSL 源（内嵌常量；VS 全屏三角形 + 4 个 PS 入口）
    // BT.601 系数模板（可读真源落点 Targets/Colorimetry/Bt601FullRange.props，构建期注入生成 Bt601Shaders.HlslSource）
    private const string HlslSourceTemplate = """
        // Fullscreen triangle: SV_VertexID in {0,1,2} -> oversized triangle covering screen (no vertex buffer)
        struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

        VSOut VSMain(uint id : SV_VertexID)
        {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
            o.uv = uv;
            return o;
        }

        SamplerState LinearSampler : register(s0);
        Texture2D TexRgb : register(t0);   // RGB path: BGRA/RGBA texture
        Texture2D TexY   : register(t0);   // YUV path: Y plane (R8)
        Texture2D TexU   : register(t1);   // U plane (R8) or NV12/NV21 UV plane (R8G8)
        Texture2D TexV   : register(t2);   // V plane (R8, planar only)

        float4 PSRgb(VSOut i) : SV_Target
        {
            return float4(TexRgb.Sample(LinearSampler, i.uv).rgb, 1.0);
        }

        // BT.601 full range (JFIF) matrix -- matches SkiaVideoPresenter CPU path
        float3 YuvToRgb(float y, float u, float v)
        {
            float d = u - 0.5019608; // 128/255
            float e = v - 0.5019608;
            return saturate(float3(
                y + 1.402 * e,
                y - 0.344136 * d - 0.714136 * e,
                y + 1.772 * d));
        }

        float4 PSYuvPlanar(VSOut i) : SV_Target
        {
            float y = TexY.Sample(LinearSampler, i.uv).r;
            float u = TexU.Sample(LinearSampler, i.uv).r;
            float v = TexV.Sample(LinearSampler, i.uv).r;
            return float4(YuvToRgb(y, u, v), 1.0);
        }

        float4 PSNv12(VSOut i) : SV_Target
        {
            float y = TexY.Sample(LinearSampler, i.uv).r;
            float2 uv = TexU.Sample(LinearSampler, i.uv).rg; // R=U, G=V
            return float4(YuvToRgb(y, uv.x, uv.y), 1.0);
        }

        float4 PSNv21(VSOut i) : SV_Target
        {
            float y = TexY.Sample(LinearSampler, i.uv).r;
            float2 vu = TexU.Sample(LinearSampler, i.uv).rg; // R=V, G=U (NV21 interleave order reversed)
            return float4(YuvToRgb(y, vu.y, vu.x), 1.0);
        }

        // Flip variants: D3D11 writes the shared texture with origin at top-left, but the Avalonia
        // Composition compositor samples it OpenGL-style (origin bottom-left), which flips the picture
        // vertically. We pre-flip UV.y when writing the shared texture so the compositor reads it upright.
        float4 PSRgbFlip(VSOut i) : SV_Target
        {
            float2 uv = float2(i.uv.x, 1.0 - i.uv.y);
            return float4(TexRgb.Sample(LinearSampler, uv).rgb, 1.0);
        }

        float4 PSYuvPlanarFlip(VSOut i) : SV_Target
        {
            float2 uv = float2(i.uv.x, 1.0 - i.uv.y);
            float y = TexY.Sample(LinearSampler, uv).r;
            float u = TexU.Sample(LinearSampler, uv).r;
            float v = TexV.Sample(LinearSampler, uv).r;
            return float4(YuvToRgb(y, u, v), 1.0);
        }

        float4 PSNv12Flip(VSOut i) : SV_Target
        {
            float2 uv = float2(i.uv.x, 1.0 - i.uv.y);
            float y = TexY.Sample(LinearSampler, uv).r;
            float2 uvChroma = TexU.Sample(LinearSampler, uv).rg; // R=U, G=V
            return float4(YuvToRgb(y, uvChroma.x, uvChroma.y), 1.0);
        }

        float4 PSNv21Flip(VSOut i) : SV_Target
        {
            float2 uv = float2(i.uv.x, 1.0 - i.uv.y);
            float y = TexY.Sample(LinearSampler, uv).r;
            float2 vu = TexU.Sample(LinearSampler, uv).rg; // R=V, G=U (NV21 interleave order reversed)
            return float4(YuvToRgb(y, vu.y, vu.x), 1.0);
        }
        """;

    private static string HlslSource => Bt601Shaders.HlslSource;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;

    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _psRgb;
    private ID3D11PixelShader? _psYuvPlanar;
    private ID3D11PixelShader? _psNv12;
    private ID3D11PixelShader? _psNv21;
    private ID3D11PixelShader? _psRgbFlip;
    private ID3D11PixelShader? _psYuvPlanarFlip;
    private ID3D11PixelShader? _psNv12Flip;
    private ID3D11PixelShader? _psNv21Flip;
    private ID3D11SamplerState? _sampler;
    private bool _shadersReady;
    private bool _disposed;

    // 帧纹理缓存（尺寸/格式变化时重建；平面 0=Y/RGB，1=U/UV，2=V）
    private readonly ID3D11Texture2D?[] _planeTextures = new ID3D11Texture2D?[3];
    private readonly ID3D11ShaderResourceView?[] _planeSrvs = new ID3D11ShaderResourceView?[3];
    private int _cachedWidth;
    private int _cachedHeight;
    private PixelFormat _cachedFormat = (PixelFormat)(-1);

    // GPU 纹理缓存
    private ID3D11Texture2D? _gpuStagingTexture;
    private int _gpuCachedWidth;
    private int _gpuCachedHeight;

    /// <summary>
    /// 初始化 <see cref="D3D11ShaderPipeline"/> 的新实例（Shader 延迟编译，首帧才付编译成本）。
    /// </summary>
    /// <param name="device">共享 D3D11 设备（不由本类释放）。</param>
    /// <param name="context">共享 D3D11 设备上下文（不由本类释放）。</param>
    internal D3D11ShaderPipeline(ID3D11Device device, ID3D11DeviceContext context)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <summary>判断像素格式是否为本管线支持的 YUV 格式。</summary>
    internal static bool IsYuvFormat(PixelFormat format) => format is
        PixelFormat.YUV420P or PixelFormat.YUV422P or PixelFormat.YUV444P or
        PixelFormat.NV12 or PixelFormat.NV21;

    /// <summary>
    /// 按 <see cref="AspectRatioMode"/> 计算软帧/硬解帧->目标（top-left 原点）的目标视口矩形。
    /// <list type="bullet">
    /// <item><see cref="AspectRatioMode.Fill"/>：拉伸填满（整目标）。</item>
    /// <item><see cref="AspectRatioMode.Uniform"/>：保持比例、居中、留黑边（子矩形）。</item>
    /// <item><see cref="AspectRatioMode.UniformToFill"/>：保持比例、居中、溢出裁剪（大于目标的矩形，仅中心可见）。</item>
    /// </list>
    /// 纯视口数学，无需改动 HLSL（Full->均匀覆盖、溢出->天然裁中心），与 Vulkan/Skia/OpenGL 语义一致。
    /// </summary>
    private static void ComputeScaleRects(
        int srcW, int srcH, int dstW, int dstH, AspectRatioMode mode,
        out int x, out int y, out int w, out int h)
    {
        x = 0; y = 0; w = dstW; h = dstH;
        if (srcW <= 0 || srcH <= 0) return;

        switch (mode)
        {
            case AspectRatioMode.Uniform:
            {
                double fit = Math.Min((double)dstW / srcW, (double)dstH / srcH);
                w = Math.Max(1, (int)(srcW * fit + 0.5));
                h = Math.Max(1, (int)(srcH * fit + 0.5));
                x = (dstW - w) / 2;
                y = (dstH - h) / 2;
                break;
            }
            case AspectRatioMode.UniformToFill:
            {
                double cover = Math.Max((double)dstW / srcW, (double)dstH / srcH);
                w = Math.Max(1, (int)(srcW * cover + 0.5));
                h = Math.Max(1, (int)(srcH * cover + 0.5));
                x = (dstW - w) / 2;
                y = (dstH - h) / 2;
                break;
            }
            case AspectRatioMode.Fill:
            default:
                break;
        }
    }

    /// <summary>
    /// 用 Shader 路径呈现软件帧到渲染目标（GPU 缩放 + 可选 YUV->RGB）。
    /// </summary>
    /// <remarks>调用方（<see cref="D3D11Renderer"/>）持锁；本方法同步 GPU 提交，无 I/O。</remarks>
    /// <param name="sw">软件帧资源（BGRA32/RGBA32/YUV420P/YUV422P/YUV444P/NV12/NV21）。</param>
    /// <param name="rtv">渲染目标视图（BackBuffer RTV）。</param>
    /// <param name="targetWidth">渲染目标宽度（像素）。</param>
    /// <param name="targetHeight">渲染目标高度（像素）。</param>
    /// <param name="mode">宽高比模式（拉伸/等比留边等）。</param>
    /// <param name="flipY">是否在采样时翻转 UV.y。共享纹理经 Avalonia Composition 导入时，
    /// 合成器按 OpenGL 风格（原点在左下）采样，需在写入共享纹理时预翻转；默认 false。</param>
    internal void Present(SoftwareFrameResource sw, ID3D11RenderTargetView rtv, int targetWidth, int targetHeight, AspectRatioMode mode, bool flipY = false)
    {
        ArgumentNullException.ThrowIfNull(sw);
        ArgumentNullException.ThrowIfNull(rtv);
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureShaders();
        EnsureFrameTextures(sw.Width, sw.Height, sw.Format);
        UploadPlanes(sw);
        RegenerateMips(); // 重建 mip 链 -> 硬件自动 LOD 三线性缩小，消摩尔纹

        // 选择 PS（Composition 共享纹理路径需预翻转 Y，抵消合成器 OpenGL 风格采样）
        ID3D11PixelShader ps = sw.Format switch
        {
            PixelFormat.BGRA32 or PixelFormat.RGBA32 => flipY ? _psRgbFlip! : _psRgb!,
            PixelFormat.YUV420P or PixelFormat.YUV422P or PixelFormat.YUV444P => flipY ? _psYuvPlanarFlip! : _psYuvPlanar!,
            PixelFormat.NV12 => flipY ? _psNv12Flip! : _psNv12!,
            PixelFormat.NV21 => flipY ? _psNv21Flip! : _psNv21!,
            _ => throw new NotSupportedException(
                $"D3D11 Shader 管线不支持像素格式 {sw.Format}。支持 BGRA32/RGBA32/YUV420P/YUV422P/YUV444P/NV12/NV21。"),
        };

        // 绑定管线状态并绘制全屏三角形
        _context.OMSetRenderTargets(rtv, null!);
        // 按 ScaleMode 计算目标视口矩形（top-left 原点）：Uniform 留黑边、UniformToFill 居中溢出裁剪
        ComputeScaleRects(sw.Width, sw.Height, targetWidth, targetHeight, mode,
            out int vx, out int vy, out int vw, out int vh);
        _context.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 1));
        _context.RSSetViewport(vx, vy, vw, vh, 0f, 1f);
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null!); // SV_VertexID 生成顶点，无输入布局
        _context.VSSetShader(_vs!);
        _context.PSSetShader(ps);
        _context.PSSetSampler(0, _sampler!);
        _context.PSSetShaderResource(0, _planeSrvs[0]!);
        if (_planeSrvs[1] is not null) _context.PSSetShaderResource(1, _planeSrvs[1]!);
        if (_planeSrvs[2] is not null) _context.PSSetShaderResource(2, _planeSrvs[2]!);

        _context.Draw(3, 0);

        // 解绑 SRV/RTV，避免下次 UpdateSubresource 时资源仍绑定在管线（D3D11 运行时会告警）
        _context.PSSetShaderResource(0, null!);
        _context.PSSetShaderResource(1, null!);
        _context.PSSetShaderResource(2, null!);
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null!);
    }

    private void EnsureGpuStagingTexture(int width, int height)
    {
        if (_gpuCachedWidth == width && _gpuCachedHeight == height && _gpuStagingTexture is not null)
            return;

        _gpuStagingTexture?.Dispose();

        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1u,
            ArraySize = 1u,
            Format = Format.NV12,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        };
        _gpuStagingTexture = _device.CreateTexture2D(desc);
        _gpuCachedWidth = width;
        _gpuCachedHeight = height;
    }

    private void ReleaseGpuStagingTexture()
    {
        _gpuStagingTexture?.Dispose();
        _gpuStagingTexture = null;
        _gpuCachedWidth = 0;
        _gpuCachedHeight = 0;
    }

    /// <summary>释放 Shader / Sampler / 帧纹理（不释放共享设备与上下文）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ReleaseGpuStagingTexture();
        ReleaseFrameTextures();
        _sampler?.Dispose();
        _sampler = null;
        _psNv21Flip?.Dispose();
        _psNv21Flip = null;
        _psNv12Flip?.Dispose();
        _psNv12Flip = null;
        _psYuvPlanarFlip?.Dispose();
        _psYuvPlanarFlip = null;
        _psRgbFlip?.Dispose();
        _psRgbFlip = null;
        _psNv21?.Dispose();
        _psNv21 = null;
        _psNv12?.Dispose();
        _psNv12 = null;
        _psYuvPlanar?.Dispose();
        _psYuvPlanar = null;
        _psRgb?.Dispose();
        _psRgb = null;
        _vs?.Dispose();
        _vs = null;
        _shadersReady = false;
    }

    // 内部实现（均在渲染器锁内执行）

    /// <summary>编译并创建全部 Shader 与采样器（懒加载，仅首次；同步原生编译）。</summary>
    private void EnsureShaders()
    {
        if (_shadersReady) return;

        // Vortice.D3DCompiler.Compiler.Compile -> 系统 d3dcompiler_47.dll（原生编译，AOT 安全）
        ReadOnlyMemory<byte> vsBlob = Compiler.Compile(HlslSource, "VSMain", "LingFanMedia.VS", "vs_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psRgbBlob = Compiler.Compile(HlslSource, "PSRgb", "LingFanMedia.PSRgb", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psYuvBlob = Compiler.Compile(HlslSource, "PSYuvPlanar", "LingFanMedia.PSYuv", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psNv12Blob = Compiler.Compile(HlslSource, "PSNv12", "LingFanMedia.PSNv12", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psNv21Blob = Compiler.Compile(HlslSource, "PSNv21", "LingFanMedia.PSNv21", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psRgbFlipBlob = Compiler.Compile(HlslSource, "PSRgbFlip", "LingFanMedia.PSRgbFlip", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psYuvFlipBlob = Compiler.Compile(HlslSource, "PSYuvPlanarFlip", "LingFanMedia.PSYuvFlip", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psNv12FlipBlob = Compiler.Compile(HlslSource, "PSNv12Flip", "LingFanMedia.PSNv12Flip", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);
        ReadOnlyMemory<byte> psNv21FlipBlob = Compiler.Compile(HlslSource, "PSNv21Flip", "LingFanMedia.PSNv21Flip", "ps_4_0", ShaderFlags.OptimizationLevel3, EffectFlags.None);

        _vs = _device.CreateVertexShader(vsBlob.Span, null!);
        _psRgb = _device.CreatePixelShader(psRgbBlob.Span, null!);
        _psYuvPlanar = _device.CreatePixelShader(psYuvBlob.Span, null!);
        _psNv12 = _device.CreatePixelShader(psNv12Blob.Span, null!);
        _psNv21 = _device.CreatePixelShader(psNv21Blob.Span, null!);
        _psRgbFlip = _device.CreatePixelShader(psRgbFlipBlob.Span, null!);
        _psYuvPlanarFlip = _device.CreatePixelShader(psYuvFlipBlob.Span, null!);
        _psNv12Flip = _device.CreatePixelShader(psNv12FlipBlob.Span, null!);
        _psNv21Flip = _device.CreatePixelShader(psNv21FlipBlob.Span, null!);

        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear, // 双线性缩放
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            ComparisonFunc = ComparisonFunction.Never,
            MinLOD = 0f,
            MaxLOD = float.MaxValue,
        });

        _shadersReady = true;
    }

}
