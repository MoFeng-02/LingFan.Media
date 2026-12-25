using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGLES;

// GlesShaderPipeline 的诊断职责段（部分类，按职责拆分，编译期等价）。
// 像素回读用于区分「画成黑」与「画对但没上屏」，属排障设施而非常态路径：
// 默认关闭，设环境变量 LINGFAN_GLES_DIAG=1 启用（与 LINGFAN_WGL_DIAG 同一范式）。
// glReadPixels 会强制 GPU 同步，常态开启会拖慢热路径，故必须门控。
internal sealed unsafe partial class GlesShaderPipeline
{
    /// <summary>诊断开关：环境变量 LINGFAN_GLES_DIAG=1 时启用像素回读诊断（进程级，只读一次）。</summary>
    private static readonly bool DiagEnabled =
        Environment.GetEnvironmentVariable("LINGFAN_GLES_DIAG") == "1";

    /// <summary>每条路径回读诊断的帧数上限：只为定位首帧问题，不长期刷屏。</summary>
    private const int DiagnosticFrameLimit = 3;

    /// <summary>软件帧路径已执行回读诊断的帧计数。</summary>
    private int _softwareDiagnosedFrames;

    /// <summary>AHB 路径已执行回读诊断的帧计数。</summary>
    private int _ahbDiagnosedFrames;

    /// <summary>软件帧路径是否还应对本帧执行回读诊断（调用后自增计数）。</summary>
    private bool ShouldDiagnoseSoftwareFrame()
    {
        if (!DiagEnabled || _softwareDiagnosedFrames >= DiagnosticFrameLimit)
            return false;
        _softwareDiagnosedFrames++;
        return true;
    }

    /// <summary>AHB 路径是否还应对本帧执行回读诊断（调用后自增计数）。</summary>
    private bool ShouldDiagnoseAhbFrame()
    {
        if (!DiagEnabled || _ahbDiagnosedFrames >= DiagnosticFrameLimit)
            return false;
        _ahbDiagnosedFrames++;
        return true;
    }

    /// <summary>
    /// 回读软件帧路径的目标矩形中心像素，用于判断「画成黑」还是「画对但没上屏」。
    /// </summary>
    /// <param name="dstWidth">目标宽度。</param>
    /// <param name="dstHeight">目标高度。</param>
    /// <param name="vx">目标矩形左上角 X。</param>
    /// <param name="vy">目标矩形左上角 Y（top-left 语义）。</param>
    /// <param name="vw">目标矩形宽。</param>
    /// <param name="vh">目标矩形高。</param>
    /// <param name="sw">本帧的软件帧资源（仅用于日志中的尺寸与格式）。</param>
    /// <remarks>
    /// 只在诊断门控开启时调用。GL 的 <c>glReadPixels</c> 原点在左下，故竖直方向要翻转。
    /// </remarks>
    private void ReadbackSoftwareCenterPixel(
        int dstWidth,
        int dstHeight,
        int vx,
        int vy,
        int vw,
        int vh,
        ISoftwareFrameResource sw)
    {
        int glY = dstHeight - vy - vh;
        int centerX = vx + (vw / 2);
        int centerY = glY + (vh / 2);

        if (centerX <= 0 || centerY <= 0 || centerX >= dstWidth || centerY >= dstHeight)
            return;

        byte* pixel = stackalloc byte[4];
        pixel[0] = 0;
        pixel[1] = 0;
        pixel[2] = 0;
        pixel[3] = 0;

        GlesNative.glReadPixels(centerX, centerY, 1, 1, GlRgba, GlUnsignedByte, pixel);

        _logger?.LogInformation(
            "[OPENGLES-SW] 回读第 {N} 帧中心 ({X},{Y}) = R{R} G{G2} B{B} A{A}；"
            + "源 {SW}x{SH} {Fmt} 目标矩形 ({VX},{VY}) {VW}x{VH} 画布 {DW}x{DH}。",
            _softwareDiagnosedFrames, centerX, centerY,
            pixel[0], pixel[1], pixel[2], pixel[3],
            sw.Width, sw.Height, sw.Format,
            vx, vy, vw, vh, dstWidth, dstHeight);
    }

    /// <summary>
    /// 回读 AHB 路径的目标矩形中心像素，用于判断「画成黑」还是「画对但没上屏」。
    /// </summary>
    /// <param name="dstWidth">目标宽度。</param>
    /// <param name="dstHeight">目标高度。</param>
    /// <param name="vx">目标矩形左上角 X。</param>
    /// <param name="vy">目标矩形左上角 Y（top-left 语义）。</param>
    /// <param name="vw">目标矩形宽。</param>
    /// <param name="vh">目标矩形高。</param>
    /// <param name="srcWidth">源帧宽。</param>
    /// <param name="srcHeight">源帧高。</param>
    /// <param name="rotationDegrees">旋转角度。</param>
    /// <remarks>
    /// 只在诊断门控开启时调用。GL 的 <c>glReadPixels</c> 原点在左下，故竖直方向要翻转。
    /// </remarks>
    private void ReadbackAhbCenterPixel(
        int dstWidth,
        int dstHeight,
        int vx,
        int vy,
        int vw,
        int vh,
        int srcWidth,
        int srcHeight,
        int rotationDegrees)
    {
        // GL 视口矩形（左下原点）：与绘制时用的换算保持一致。
        int glY = dstHeight - vy - vh;

        int centerX = vx + (vw / 2);
        int centerY = glY + (vh / 2);

        if (centerX <= 0 || centerY <= 0 || centerX >= dstWidth || centerY >= dstHeight)
            return;

        uint glErrorBefore = GlesNative.glGetError();

        byte* pixel = stackalloc byte[4];
        pixel[0] = 0;
        pixel[1] = 0;
        pixel[2] = 0;
        pixel[3] = 0;

        GlesNative.glReadPixels(centerX, centerY, 1, 1, GlRgba, GlUnsignedByte, pixel);

        uint glErrorAfter = GlesNative.glGetError();

        _logger?.LogInformation(
            "[OPENGLES-AHB] 回读第 {N} 帧中心 ({X},{Y}) = R{R} G{G2} B{B} A{A}；"
            + "源 {SW}x{SH} rot={Rot} 目标矩形 ({VX},{VY}) {VW}x{VH} 画布 {DW}x{DH}；GL 错误 前=0x{E1:X} 后=0x{E2:X}。",
            _ahbDiagnosedFrames, centerX, centerY,
            pixel[0], pixel[1], pixel[2], pixel[3],
            srcWidth, srcHeight, rotationDegrees,
            vx, vy, vw, vh, dstWidth, dstHeight,
            glErrorBefore, glErrorAfter);
    }
}