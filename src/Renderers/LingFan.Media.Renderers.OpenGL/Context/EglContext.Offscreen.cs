using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGL.Context;

// EglContext 的离屏上下文段（CreateOffscreen 无窗口创建路径），部分类，由 EglContext.cs 按职责拆分，编译期等价。
internal sealed unsafe partial class EglContext
{
    /// <summary>
    /// 创建工厂级离屏 GL 上下文（EGL surfaceless 显示 + pbuffer 表面 + 桌面 GL 3.3），作为共享组所有者。
    /// 供 <see cref="OpenGLOffscreenDeviceContext"/> 在解码器初始化前建立，使解码侧产出的 GL 纹理
    /// 经共享组对渲染器 on-screen 上下文可见（零拷贝路径的共享组基础）。
    /// <para><b>跨平台一致性</b>：使用 <c>eglGetDisplay(EGL_DEFAULT_DISPLAY)</c> 获取默认显示，
    /// 与渲染器 on-screen 上下文经 <c>X11WindowHandle.Display</c>（同一 X 服务器默认显示）获取的 EGLDisplay 为同一实例，
    /// 故二者可经 shareContext 共享同一共享组（同 D3D11 单适配器前提）。</para>
    /// </summary>
    public static EglContext CreateOffscreen(ILogger? logger = null)
    {
        // Android 仅支持 OpenGL ES：API 绑定与 renderable type 必须用 ES 族——
        // 桌面 GL 位（EGL_OPENGL_API / EGL_OPENGL_BIT）在 Android 平台 EGL 上不被支持，
        // eglChooseConfig 会以 EGL_BAD_ATTRIBUTE 失败。桌面 GL（Windows/Linux WGL/EGL）不受影响。
        bool isGles = OperatingSystem.IsAndroid();
        uint api = isGles ? EglOpenglEsApi : EglOpenglApi;
        uint renderableType = isGles ? EglOpenglEsBit : EglOpenglBit;

        // Linux 同设备零拷贝（LINGFAN_EGL_DEVICE_DRM=1 启用）：经 EGL_EXT_platform_device 选择
        // 硬件 EGL 设备（跳过 EGL_MESA_device_software 软件设备），使离屏上下文与 VAAPI 解码
        // 同设备（Intel iGPU）——dma_buf 导入即可用。默认显示在 Xvfb 下落到 llvmpipe，
        // 无法导入 GPU dma_buf（eglCreateImageKHR 每帧失败 -> 逐帧 CPU 回落 -> 帧卡）。
        // 任一环节失败回落默认显示（行为与未启用一致）。
        nint display = OperatingSystem.IsLinux()
            && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("LINGFAN_EGL_DEVICE_DRM"))
            ? TryOpenHardwareDeviceDisplay(logger) : nint.Zero;
        if (display == nint.Zero)
        {
            logger?.LogInformation("[EGL-DEVICE] 离屏显示 = 默认（EGL_DEFAULT_DISPLAY；Xvfb 下通常为软件栈，无法导入 GPU dma_buf）。");
            display = EglNative.eglGetDisplay(nint.Zero); // EGL_DEFAULT_DISPLAY
        }
        else
        {
            logger?.LogInformation("[EGL-DEVICE] 离屏显示 = EGL 硬件设备（EGL_EXT_platform_device，与 VAAPI 解码同设备）。");
        }
        if (display == nint.Zero)
            throw new InvalidOperationException("EGL：eglGetDisplay(DEFAULT) 失败（无可用 EGL 显示）。");

        int major = 0, minor = 0;
        if (EglNative.eglInitialize(display, &major, &minor) == 0)
            throw new InvalidOperationException($"EGL：eglInitialize 失败（0x{EglNative.eglGetError():X8}）。");

        // 显示级扩展自报：dma_buf 导入能力（EGL_EXT_image_dma_buf_import[_modifiers]）是零拷贝导入前置。
        // 函数指针可解析 不等于 本显示支持——Mesa 对不支持导入的显示直接以 EGL_BAD_PARAMETER 拒绝 eglCreateImageKHR。
        nint dispExtsPtr = EglNative.eglQueryString(display, EglDeviceExtensions);
        string dispExts = dispExtsPtr != nint.Zero
            ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8(dispExtsPtr) ?? string.Empty
            : string.Empty;
        logger?.LogInformation(
            "[EGL-DEVICE] 离屏显示扩展：dma_buf_import={Import} import_modifiers={Modifiers}",
            dispExts.Contains("EGL_EXT_image_dma_buf_import", StringComparison.Ordinal),
            dispExts.Contains("EGL_EXT_image_dma_buf_import_modifiers", StringComparison.Ordinal));

        if (isGles)
        {
            // Android：ES 是 EGL 默认绑定 API，且部分线程上下文下显式 eglBindAPI 会以
            // EGL_BAD_DISPLAY 拒绝——直接跳过（默认绑定即所需 ES），避免无意义的平台差异。
        }
        else if (EglNative.eglBindAPI(api) == 0)
            throw new InvalidOperationException($"EGL：eglBindAPI(0x{api:X4}) 失败（0x{EglNative.eglGetError():X8}，无法绑定所需 GL API）。");

        nint config = ChooseConfigWithWindowPbufferFallback(display, renderableType, logger);
        if (config == nint.Zero)
            throw new InvalidOperationException($"EGL：离屏 eglChooseConfig 失败（0x{EglNative.eglGetError():X8}）。");

        int[] ctxAttribs =
        {
            (int)EglContextClientVersion, 3,
            (int)EglNone,
        };
        nint context;
        fixed (int* c = ctxAttribs)
            context = EglNative.eglCreateContext(display, config, nint.Zero, c);
        if (context == nint.Zero)
            throw new InvalidOperationException($"EGL：离屏 eglCreateContext 失败（0x{EglNative.eglGetError():X8}）。");

        // pbuffer 表面（1x1）：离屏上下文经此 MakeCurrent，无需可见窗口。
        int[] pbAttribs =
        {
            (int)EglWidth, 1,
            (int)EglHeight, 1,
            (int)EglNone,
        };
        nint surface;
        fixed (int* p = pbAttribs)
            surface = EglNative.eglCreatePbufferSurface(display, config, p);
        if (surface == nint.Zero)
            throw new InvalidOperationException($"EGL：离屏 eglCreatePbufferSurface 失败（0x{EglNative.eglGetError():X8}）。");

        if (EglNative.eglMakeCurrent(display, surface, surface, context) == 0)
            throw new InvalidOperationException($"EGL：离屏 eglMakeCurrent 失败（0x{EglNative.eglGetError():X8}）。");

        return new EglContext(display, surface, context, logger);
    }

}
