using System.Runtime.InteropServices;
using LingFan.Media.GPUShare.D3D11;
using LingFan.Media.Samples.Effects;

namespace LingFan.Media.Samples.Effects.Simple;

/// <summary>Colour grade effect algorithm expressed as a compute shader stage over the library GPU processor.</summary>
internal static class ColorGradeGpuStage
{
    private const int ThreadGroupSize = 8;

    private const string HlslSource = """
        cbuffer GradeConstants : register(b0)
        {
            float brightness;
            float contrast;
            float saturation;
            float pad0;
            uint width;
            uint height;
            uint pad1;
            uint pad2;
        };

        Texture2D<float4> texColor : register(t0);
        RWTexture2D<unorm float4> outTex : register(u0);

        [numthreads(8, 8, 1)]
        void CSMain(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= width || id.y >= height)
                return;

            float3 rgb = texColor.Load(int3(id.xy, 0)).rgb;
            float3 tone = (rgb - 0.5) * contrast + 0.5 + brightness;
            float luma = dot(tone, float3(0.2126, 0.7152, 0.0722));
            float3 graded = saturation * tone + (1.0 - saturation) * luma;
            float3 finalColor = clamp(floor(graded * 255.0 + 0.5), 0.0, 255.0) / 255.0;
            outTex[id.xy] = float4(finalColor, 1.0);
        }
        """;

    /// <summary>Creates the library stage descriptor for the colour grade compute shader.</summary>
    public static D3D11GpuStageDescriptor CreateDescriptor()
    {
        return new D3D11GpuStageDescriptor(HlslSource, "CSMain")
        {
            ThreadGroupX = ThreadGroupSize,
            ThreadGroupY = ThreadGroupSize,
        };
    }

    /// <summary>Packs the shader parameters into the 32-byte constant buffer layout.</summary>
    public static byte[] PackParameters(int width, int height, ColorGradeParameters parameters)
    {
        var values = new StageConstants
        {
            Brightness = (float)parameters.Brightness,
            Contrast = (float)parameters.Contrast,
            Saturation = (float)parameters.Saturation,
            Width = (uint)width,
            Height = (uint)height,
        };
        var bytes = new byte[Marshal.SizeOf<StageConstants>()];
        MemoryMarshal.Write(bytes, in values);
        return bytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StageConstants
    {
        public float Brightness;
        public float Contrast;
        public float Saturation;
        public float Pad0;
        public uint Width;
        public uint Height;
        public uint Pad1;
        public uint Pad2;
    }
}
