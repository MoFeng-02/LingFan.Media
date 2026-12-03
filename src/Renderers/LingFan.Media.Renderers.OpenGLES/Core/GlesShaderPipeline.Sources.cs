namespace LingFan.Media.Renderers.OpenGLES;

// GlesShaderPipeline 的着色器源职责段（部分类，按职责拆分，编译期等价）。
// 着色器逻辑与桌面 OpenGL/D3D11 同源；BT.601 系数真源在 Targets/Colorimetry，构建期注入。
internal sealed unsafe partial class GlesShaderPipeline
{
    // 顶点着色器：与桌面 OpenGL 同源（GLES 3.0 支持 layout(location) + in/out）。
    private const string VertexShaderSource = """
        #version 300 es
        layout(location = 0) in vec2 aPos;
        layout(location = 1) in vec2 aUV;
        out vec2 vUV;
        void main() {
            vUV = aUV;
            gl_Position = vec4(aPos, 0.0, 1.0);
        }
        """;

    // RGB 路径：BGRA 数据经 .bgra 还原为显示顺序（与 D3D11 B8G8R8A8 直通语义一致）。
    // uRotation 处理容器元数据给出的显示旋转（0/90/180/270）：像素本身不转，采样时转置 uv。
    private const string RgbFragmentSource = """
        #version 300 es
        precision highp float;
        in vec2 vUV;
        out vec4 fragColor;
        uniform sampler2D uTex;
        uniform int uIsBgra;
        uniform int uRotation;
        void main() {
            vec2 uv = vUV;
            if (uRotation == 1) { uv = vec2(vUV.y, 1.0 - vUV.x); }
            else if (uRotation == 2) { uv = vec2(1.0 - vUV.x, 1.0 - vUV.y); }
            else if (uRotation == 3) { uv = vec2(1.0 - vUV.y, vUV.x); }
            vec4 c = texture(uTex, uv);
            fragColor = (uIsBgra == 1) ? c.bgra : c;
        }
        """;

    // YUV 三平面（BT.601 全范围，系数与 D3D11 YuvToRgb 一致，色彩不漂移）
    // BT.601 系数模板（可读真源落点 Targets/Colorimetry/Bt601FullRange.props，构建期注入生成 Bt601Shaders.YuvFragmentSource）
    private const string YuvFragmentSourceTemplate = """
        #version 300 es
        precision highp float;
        in vec2 vUV;
        out vec4 fragColor;
        uniform sampler2D uY;
        uniform sampler2D uU;
        uniform sampler2D uV;
        void main() {
            float y = texture(uY, vUV).r;
            float u = texture(uU, vUV).r;
            float v = texture(uV, vUV).r;
            float r = y + 1.402 * (v - 0.5);
            float g = y - 0.344136 * (u - 0.5) - 0.714136 * (v - 0.5);
            float b = y + 1.772 * (u - 0.5);
            fragColor = vec4(clamp(r, 0.0, 1.0), clamp(g, 0.0, 1.0), clamp(b, 0.0, 1.0), 1.0);
        }
        """;

    private static string YuvFragmentSource => Bt601Shaders.YuvFragmentSource;

    // NV12/NV21 半平面（UV 交错；uSwap 区分 NV12(U=R,V=G) 与 NV21(V=R,U=G)）
    // BT.601 系数模板（可读真源落点 Targets/Colorimetry/Bt601FullRange.props，构建期注入生成 Bt601Shaders.NvFragmentSource）
    private const string NvFragmentSourceTemplate = """
        #version 300 es
        precision highp float;
        in vec2 vUV;
        out vec4 fragColor;
        uniform sampler2D uY;
        uniform sampler2D uUV;
        uniform int uSwap;
        void main() {
            float y = texture(uY, vUV).r;
            vec2 uv = texture(uUV, vUV).rg;
            float u = (uSwap == 1) ? uv.g : uv.r;
            float v = (uSwap == 1) ? uv.r : uv.g;
            float r = y + 1.402 * (v - 0.5);
            float g = y - 0.344136 * (u - 0.5) - 0.714136 * (v - 0.5);
            float b = y + 1.772 * (u - 0.5);
            fragColor = vec4(clamp(r, 0.0, 1.0), clamp(g, 0.0, 1.0), clamp(b, 0.0, 1.0), 1.0);
        }
        """;

    private static string NvFragmentSource => Bt601Shaders.NvFragmentSource;
}