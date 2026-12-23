using System.Buffers;
using Vortice.D3DCompiler;

namespace LingFan.Media.Renderers.D3D11.Shaders;

// D3D11ShaderPipeline 的 生命周期与着色器构建段（Dispose/EnsureShaders），部分类，由 D3D11ShaderPipeline.cs 按职责拆分，编译期等价。
internal sealed partial class D3D11ShaderPipeline
{
    /// <summary>释放 Shader / Sampler / 帧纹理（不释放共享设备与上下文）。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ReleaseGpuSamplingTexture();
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
