using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGL.Context;

/// <summary>
/// Linux EGL 桌面 GL 上下文（libEGL，X11 Window）。
/// </summary>
/// <remarks>
/// <para>创建流程：<c>eglBindAPI(EGL_OPENGL_API)</c> -> <c>eglGetDisplay</c> -> <c>eglInitialize</c> ->
/// <c>eglChooseConfig</c>（RGBA8 + 深度 24 + 模板 8，桌面 GL 可渲染）->
/// <c>eglCreateContext</c>（客户端版本 3）-> <c>eglCreateWindowSurface</c> -> <c>eglMakeCurrent</c> ->
/// <see cref="GLNative.LoadModern"/>。</para>
/// <para>Display 由调用方经 <see cref="X11WindowHandle"/> 提供（本类型不引入 X11 绑定）；
/// 仅在 <see cref="OperatingSystem.IsLinux"/> 下被构造，Windows 上永不被实例化。</para>
/// </remarks>
internal sealed unsafe partial class EglContext : IGlContext
{
    private const uint EglSurfaceType = 0x3033;
    private const uint EglWindowBit = 0x0004;
    private const uint EglPbufferBit = 0x0001;
    private const uint EglRenderableType = 0x3040;
    private const uint EglOpenglBit = 0x0008;
    private const uint EglRedSize = 0x3024;
    private const uint EglGreenSize = 0x3023;
    private const uint EglBlueSize = 0x3022;
    private const uint EglAlphaSize = 0x3021;
    private const uint EglDepthSize = 0x3025;
    private const uint EglStencilSize = 0x3026;
    private const uint EglNone = 0x3038;
    private const uint EglWidth = 0x3057;
    private const uint EglHeight = 0x3056;
    private const uint EglContextClientVersion = 0x3098;
    private const uint EglOpenglApi = 0x30A0;
    private const uint EglOpenglEsApi = 0x3080;
    private const uint EglOpenglEsBit = 0x0040; // EGL_OPENGL_ES3_BIT
    private const uint EglPlatformDeviceExt = 0x313F;   // EGL_PLATFORM_DEVICE_EXT
    private const int EglDeviceExtensions = 0x3055;     // EGL_EXTENSIONS

    private nint _display;
    private nint _surface;
    private nint _context;
    private readonly ILogger? _logger;
    // 共享显示路径下为 false：EGLDisplay 由离屏共享组所有者持有生命周期，本实例仅复用、不参与 eglInitialize/eglTerminate。
    private bool _ownsDisplay;

    public int GlMajor { get; private set; } = 3;
    public int GlMinor { get; private set; } = 3;

    /// <summary>GL 上下文句柄（EGLContext）。作为 <see cref="IGpuDeviceContext"/> 的 DeviceHandle / 共享组句柄。</summary>
    public nint ContextHandle => _context;

    /// <summary>平台显示句柄（EGLDisplay）。作为 <see cref="IGpuDeviceContext"/> 的 ContextHandle（解码侧 interop 用）。</summary>
    public nint PlatformDisplay => _display;

    public EglContext(nint display, nint window, ILogger? logger = null, nint shareContext = default)
    {
        if (display == nint.Zero)
            throw new ArgumentNullException(nameof(display));
        if (window == nint.Zero)
            throw new ArgumentNullException(nameof(window));
        _logger = logger;
        _display = EglNative.eglGetDisplay(display);
        if (_display == nint.Zero)
            throw new InvalidOperationException("EGL：eglGetDisplay 失败（Display 无效）。");

        int major = 0, minor = 0;
        if (EglNative.eglInitialize(_display, &major, &minor) == 0)
            throw new InvalidOperationException($"EGL：eglInitialize 失败（0x{EglNative.eglGetError():X8}）。");
        _ownsDisplay = true;

        CreateOnDisplay(window, shareContext, major, minor);
    }

    /// <summary>内部构造：直接持有已建好的 display/surface/context（离屏 pbuffer 路径复用）。离屏为共享组所有者，拥有 EGLDisplay 生命周期。</summary>
    private EglContext(nint display, nint surface, nint context, ILogger? logger)
    {
        _display = display;
        _surface = surface;
        _context = context;
        _logger = logger;
        _ownsDisplay = true;
        GLNative.LoadModern();
        GlVersionQuery.Query(out int vMajor, out int vMinor);
        if (vMajor != 0) GlMajor = vMajor;
        if (vMinor != 0) GlMinor = vMinor;
        EglNative.eglMakeCurrent(_display, nint.Zero, nint.Zero, nint.Zero);
    }

    /// <summary>私有构造：在已初始化的共享 EGLDisplay 上建上下文（不拥有生命周期）。</summary>
    private EglContext(nint display, ILogger? logger, bool ownsDisplay)
    {
        _display = display;
        _logger = logger;
        _ownsDisplay = ownsDisplay;
    }

    /// <summary>
    /// 在离屏共享组所有者的<b>已初始化</b> EGLDisplay 上创建上屏上下文（不重复 eglGetDisplay/eglInitialize、
    /// 不拥有显示生命周期）。保证与离屏上下文处于<b>同一 EGLDisplay</b>——EGL 共享组仅在同 EGLDisplay 内有效，
    /// 跨显示连接创建的共享上下文会被驱动拒绝（<c>eglCreateContext</c> 返回 NULL）。
    /// </summary>
    internal static EglContext CreateOnSharedDisplay(nint sharedDisplay, nint window, ILogger? logger, nint shareContext)
    {
        if (sharedDisplay == nint.Zero)
            throw new ArgumentNullException(nameof(sharedDisplay));
        if (window == nint.Zero)
            throw new ArgumentNullException(nameof(window));
        var ctx = new EglContext(sharedDisplay, logger, ownsDisplay: false);
        ctx.CreateOnDisplay(window, shareContext, 0, 0);
        return ctx;
    }

    /// <summary>
    /// 选择 EGL config：桌面平台首选 WINDOW|PBUFFER 位；设备显示（EGL_EXT_platform_device）无窗口系统，
    /// WINDOW_BIT config 不存在且 eglChooseConfig 以"0 个匹配 + 无错误"返回——此时降级 PBUFFER-only
    /// （窗口呈现经 CreateOnDisplay 的 pbuffer 回退路径）。
    /// </summary>
    private static unsafe nint ChooseConfigWithWindowPbufferFallback(nint display, uint renderableType, ILogger? logger)
    {
        nint config = nint.Zero;
        int numConfig = 0;

        int[] windowAttribs =
        {
            (int)EglSurfaceType, (int)(EglWindowBit | EglPbufferBit),
            (int)EglRenderableType, (int)renderableType,
            (int)EglRedSize, 8,
            (int)EglGreenSize, 8,
            (int)EglBlueSize, 8,
            (int)EglAlphaSize, 8,
            (int)EglDepthSize, 24,
            (int)EglStencilSize, 8,
            (int)EglNone,
        };
        fixed (int* a = windowAttribs)
        {
            if (EglNative.eglChooseConfig(display, a, &config, 1, &numConfig) != 0 && numConfig > 0)
                return config;
        }

        int[] pbufferAttribs =
        {
            (int)EglSurfaceType, (int)EglPbufferBit,
            (int)EglRenderableType, (int)renderableType,
            (int)EglRedSize, 8,
            (int)EglGreenSize, 8,
            (int)EglBlueSize, 8,
            (int)EglAlphaSize, 8,
            (int)EglDepthSize, 24,
            (int)EglStencilSize, 8,
            (int)EglNone,
        };
        fixed (int* a = pbufferAttribs)
        {
            if (EglNative.eglChooseConfig(display, a, &config, 1, &numConfig) != 0 && numConfig > 0)
            {
                logger?.LogInformation("EGL：无 WINDOW_BIT config（设备显示无窗口系统），降级 PBUFFER-only config。");
                return config;
            }
        }
        return nint.Zero;
    }

    private void CreateOnDisplay(nint window, nint shareContext, int major, int minor)
    {
        if (EglNative.eglBindAPI(EglOpenglApi) == 0)
            throw new InvalidOperationException("EGL：eglBindAPI(EGL_OPENGL_API) 失败（无法绑定桌面 GL）。");

        nint config = ChooseConfigWithWindowPbufferFallback(_display, EglOpenglBit, _logger);
        if (config == nint.Zero)
            throw new InvalidOperationException($"EGL：eglChooseConfig 失败（0x{EglNative.eglGetError():X8}）。");

        int[] ctxAttribs =
        {
            (int)EglContextClientVersion, 3,
            (int)EglNone,
        };
        fixed (int* c = ctxAttribs)
            _context = EglNative.eglCreateContext(_display, config, shareContext, c);
        if (_context == nint.Zero)
            throw new InvalidOperationException($"EGL：eglCreateContext 失败（0x{EglNative.eglGetError():X8}）。");

        int[] surfAttribs = { (int)EglNone };
        fixed (int* s = surfAttribs)
            _surface = EglNative.eglCreateWindowSurface(_display, config, window, s);
        if (_surface == nint.Zero)
        {
            // 设备显示（EGL_EXT_platform_device）无窗口系统：X11 原生窗口在其上非法（EGL_BAD_NATIVE_WINDOW）。
            // 回落 1x1 pbuffer 维持呈现闭环——零拷贝的验证值在帧导入/采样，不在像素出窗；桌面 X11 会话不受影响。
            int surfErr = EglNative.eglGetError();
            int[] pbAttribs = { (int)EglWidth, 1, (int)EglHeight, 1, (int)EglNone };
            fixed (int* p = pbAttribs)
                _surface = EglNative.eglCreatePbufferSurface(_display, config, p);
            if (_surface == nint.Zero)
                throw new InvalidOperationException(
                    $"EGL：eglCreateWindowSurface（0x{surfErr:X8}）与 pbuffer 回落（0x{EglNative.eglGetError():X8}）均失败。");
            _logger?.LogWarning(
                "EGL：eglCreateWindowSurface 失败（0x{Err:X8}），已回落 1×1 pbuffer 呈现（设备显示无窗口系统）。",
                surfErr);
        }

        if (EglNative.eglMakeCurrent(_display, _surface, _surface, _context) == 0)
            throw new InvalidOperationException($"EGL：eglMakeCurrent 失败（0x{EglNative.eglGetError():X8}）。");

        GLNative.LoadModern();
        GlVersionQuery.Query(out int vMajor, out int vMinor);
        if (vMajor != 0) GlMajor = vMajor;
        if (vMinor != 0) GlMinor = vMinor;
        _logger?.LogInformation("EGL：GL 上下文建立成功（EGL {EMajor}.{EMinor}，GL {GMajor}.{GMinor}）。",
            major, minor, GlMajor, GlMinor);

        // 释放：EGL 上下文具线程亲和性。创建于 Attach 线程，渲染在管线线程 Present 中发生，
        // 需在此解绑，使渲染线程可经 MakeCurrent 重新绑定（否则同 WGL 会因已有线程占用而失败）。
        EglNative.eglMakeCurrent(_display, nint.Zero, nint.Zero, nint.Zero);
    }


    public void MakeCurrent()
    {
        if (_context == nint.Zero)
            throw new InvalidOperationException("EGL：上下文已释放，无法绑定。");
        // 返回值必须校验（同 WglContext）：绑定失败静默继续会让后续 GL 调用在无效上下文上执行。
        if (EglNative.eglMakeCurrent(_display, _surface, _surface, _context) == 0)
            throw new InvalidOperationException(
                $"EGL：eglMakeCurrent 失败（0x{EglNative.eglGetError():X8}），上下文可能被其他线程占用。");
    }

    public void ReleaseCurrent() => EglNative.eglMakeCurrent(_display, nint.Zero, nint.Zero, nint.Zero);

    public void SwapBuffers() => EglNative.eglSwapBuffers(_display, _surface);

    public void Dispose()
    {
        if (_display != nint.Zero)
        {
            EglNative.eglMakeCurrent(_display, nint.Zero, nint.Zero, nint.Zero);
            if (_surface != nint.Zero) EglNative.eglDestroySurface(_display, _surface);
            if (_context != nint.Zero) EglNative.eglDestroyContext(_display, _context);
            // 共享显示路径（上屏复用离屏所有者 EGLDisplay）不在此终止显示——生命周期由离屏所有者持有。
            if (_ownsDisplay) EglNative.eglTerminate(_display);
        }
        _surface = nint.Zero;
        _context = nint.Zero;
        _display = nint.Zero;
    }
}
