using System.Runtime.InteropServices;
using System.Text;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Metal Shader 渲染管线：GPU 缩放（信箱/裁剪）+ YUV->RGB（BT.601 全范围）转换。
/// </summary>
/// <remarks>
/// <para><b>职责</b>：帧尺寸与渲染目标不一致（GPU 缩放），或像素格式为 YUV 系
/// （YUV420P/YUV422P/YUV444P/NV12/NV21）时，走全屏 quad + 片元着色器采样呈现。</para>
/// <para><b>与 <c>LingFan.Media.Renderers.OpenGLES.Core.GlesShaderPipeline</c> 的差异</b>：</para>
/// <list type="bullet">
/// <item>着色器语言为 Metal Shading Language（MSL），而非 GLSL；YUV 转 RGB 系数（BT.601 全范围）与 GLES 相同，色彩一致。</item>
/// <item>MSL 经 <c>newLibraryWithSource:options:error:</c> 运行期编译，不依赖 .metal 编译工具链。</item>
/// <item>顶点缩放（信箱/裁剪）在顶点着色器内以 scale/offset 实现，避开 setViewport/setScissorRect 的结构体按值传参（跨架构 ABI 风险）。</item>
/// <item>源纹理上传走 <c>replaceRegion:mipmapLevel:withBytes:bytesPerRow:</c>；逐行上传以支持非零 stride 的零拷贝帧。</item>
/// </list>
/// <para><b>支持格式</b>：与 GLES 相同——BGRA32 / RGBA32 / RGB24 / YUV420P / YUV422P / YUV444P / NV12 / NV21。
/// 10-bit（P010 / YUV420P10）由解码侧解包为 BGRA32 后流入，渲染器仅消费 BGRA32。</para>
/// <para><b>异步策略</b>：全部同步（native 分类）——MSL 编译与 GPU 提交均为同步原生调用，无 I/O await；包 async/Task.Run 即为伪异步。</para>
/// <para><b>线程安全</b>：所有方法由 <see cref="MetalRenderer"/> 在其 <c>_gate</c> 锁内调用，本类不再加锁。</para>
/// <para><b>资源所有权</b>：设备由渲染器持有（不 Dispose）；库/管线状态/顶点缓冲由本类持有，<see cref="Dispose"/> 释放；
/// 每帧源纹理（+1）在 Present 内 <see cref="AppleRuntime.objc_release"/>，自动释放对象由渲染器的 autorelease 池回收。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射；Metal 调用经 <c>Apple.Shared</c> 互操作层（零反射 [LibraryImport]）。</para>
/// <para><b>分部划分</b>：Program 分部管 MSL 源码、管线编译与纹理上传；Present 分部管软帧与 GPU 纹理呈现通路。本文件为生命周期与公共计算。</para>
/// </remarks>
internal sealed unsafe partial class MetalShaderPipeline : IDisposable
{
    private readonly ILogger? _logger;
    private readonly nint _device;
    private readonly nint _queue;
    private bool _disposed;
    private bool _initialized;

    /// <summary>初始化 <see cref="MetalShaderPipeline"/>（仅保存设备/队列与日志器；Metal 资源延迟到首次 <see cref="Present"/>，
    /// 彼时可绘制层已就绪、处于 autorelease 池内）。</summary>
    /// <param name="device">MTLDevice*（来自 <see cref="MetalContext"/>，本类不释放）。</param>
    /// <param name="queue">MTLCommandQueue*（来自 <see cref="MetalContext"/>，本类不释放，持久复用）。</param>
    /// <param name="logger">日志器（可为 null）。</param>
    internal MetalShaderPipeline(nint device, nint queue, ILogger? logger = null)
    {
        _device = device;
        _queue = queue;
        _logger = logger;
    }

    /// <summary>判断像素格式是否为本管线支持的 YUV 格式（与 GLES 同源）。</summary>
    internal static bool IsYuvFormat(PixelFormat format) => format is
        PixelFormat.YUV420P or PixelFormat.YUV422P or PixelFormat.YUV444P or
        PixelFormat.NV12 or PixelFormat.NV21;

    // 视口计算

    /// <summary>按 <see cref="AspectRatioMode"/> 计算源尺寸到目标尺寸的缩放因子（裁剪空间，居中，offset 恒为 0）。
    /// 纯视口数学，无需改动着色器。</summary>
    private static void ComputeScale(int srcW, int srcH, int dstW, int dstH, AspectRatioMode mode,
        out float sx, out float sy)
    {
        sx = 1f; sy = 1f;
        if (srcW <= 0 || srcH <= 0) return;

        switch (mode)
        {
            case AspectRatioMode.Uniform:
            {
                double fit = Math.Min((double)dstW / srcW, (double)dstH / srcH);
                sx = (float)(srcW * fit / dstW);
                sy = (float)(srcH * fit / dstH);
                break;
            }
            case AspectRatioMode.UniformToFill:
            {
                double cover = Math.Max((double)dstW / srcW, (double)dstH / srcH);
                sx = (float)(srcW * cover / dstW);
                sy = (float)(srcH * cover / dstH);
                break;
            }
            case AspectRatioMode.Fill:
            default:
                break;
        }
    }

    private static string ErrorString(nint error)
    {
        if (error == nint.Zero) return "（无错误信息）";
        nint desc = AppleRuntime.objc_msgSend(error, AppleRuntime.Sel("localizedDescription"));
        if (desc == nint.Zero) return "（无法读取错误描述）";
        nint utf8 = AppleRuntime.objc_msgSend(desc, AppleRuntime.Sel("UTF8String"));
        if (utf8 == nint.Zero) return "（UTF8String 为空）";
        return Marshal.PtrToStringUTF8(utf8) ?? "（解码失败）";
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_vbo != nint.Zero) { AppleRuntime.objc_release(_vbo); _vbo = nint.Zero; }
        if (_rgbPipeline != nint.Zero) { AppleRuntime.objc_release(_rgbPipeline); _rgbPipeline = nint.Zero; }
        if (_yuvPipeline != nint.Zero) { AppleRuntime.objc_release(_yuvPipeline); _yuvPipeline = nint.Zero; }
        if (_nvPipeline != nint.Zero) { AppleRuntime.objc_release(_nvPipeline); _nvPipeline = nint.Zero; }
        if (_library != nint.Zero) { AppleRuntime.objc_release(_library); _library = nint.Zero; }
        ReleasePlaneTextureCache();
        _logger?.LogDebug("Metal Shader 管线已释放");
    }
}
