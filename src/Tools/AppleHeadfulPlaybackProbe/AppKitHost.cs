using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;

namespace AppleHeadfulPlaybackProbe;

/// <summary>
/// 宿主窗口层：在 macOS GUI 会话内创建 NSWindow 与内容视图（NSView*），作为 <see cref="IRenderTarget"/>
/// 的 Pointer 句柄交给 Metal 渲染器。渲染器在 Attach 时自建 CAMetalLayer 并挂到该视图。
/// </summary>
internal sealed partial class AppKitHost : IDisposable
{
    private const string AppKitPath = "/System/Library/Frameworks/AppKit.framework/AppKit";
    private const string QuartzCorePath = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    private nint _app;
    private nint _window;
    private nint _view;
    private nint _runLoopMode;
    private nint _distantPast;
    private bool _disposed;

    /// <summary>内容视图指针（NSView*），作为 Pointer 渲染目标句柄。</summary>
    public nint View => _view;

    /// <summary>内容区像素宽（点宽 × backing 缩放）。</summary>
    public int PixelWidth { get; }

    /// <summary>内容区像素高（点高 × backing 缩放）。</summary>
    public int PixelHeight { get; }

    /// <summary>窗口 backing 缩放系数。</summary>
    public float Scale { get; }

    private AppKitHost(nint app, nint window, nint view, int pixelWidth, int pixelHeight, float scale)
    {
        _app = app;
        _window = window;
        _view = view;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Scale = scale;
    }

    /// <summary>创建并显示一个带标题栏的窗口。必须在主线程调用。</summary>
    /// <param name="width">内容区点宽。</param>
    /// <param name="height">内容区点高。</param>
    /// <param name="title">窗口标题。</param>
    /// <returns>宿主对象；调用方 Dispose 时关闭窗口并释放。</returns>
    public static unsafe AppKitHost Create(int width, int height, string title)
    {
        // AppKit 与 QuartzCore 在纯 .NET 控制台进程内需显式加载：objc_getClass 只能查到已注册到运行时的类。
        if (!NativeLibrary.TryLoad(AppKitPath, typeof(AppKitHost).Assembly, null, out _))
            throw new InvalidOperationException("无法加载 AppKit（当前进程不在 macOS GUI 会话内）。");
        if (!NativeLibrary.TryLoad(QuartzCorePath, typeof(AppKitHost).Assembly, null, out _))
            throw new InvalidOperationException("无法加载 QuartzCore（CAMetalLayer 不可用）。");

        nint appClass = AppleRuntime.Class("NSApplication");
        nint windowClass = AppleRuntime.Class("NSWindow");
        if (appClass == nint.Zero || windowClass == nint.Zero)
            throw new InvalidOperationException("AppKit 类未注册（NSApplication / NSWindow 不可用）。");

        nint app = AppleRuntime.objc_msgSend(appClass, AppleRuntime.Sel("sharedApplication"));
        if (app == nint.Zero)
            throw new InvalidOperationException("NSApplication.sharedApplication 返回 nil。");
        AppleRuntime.objc_msgSend(app, AppleRuntime.Sel("setActivationPolicy:"), (nuint)0);

        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        nint window;
        try
        {
            nint alloc = AppleRuntime.objc_msgSend(windowClass, AppleRuntime.Sel("alloc"));
            var rect = new NsRect { X = 0, Y = 0, Width = width, Height = height };
            window = Native.SendWindowInit(alloc, AppleRuntime.Sel("initWithContentRect:styleMask:backing:defer:"),
                rect, 15, 2, 0);
            if (window == nint.Zero)
                throw new InvalidOperationException("NSWindow 创建失败。");

            AppleRuntime.objc_msgSend(window, AppleRuntime.Sel("setTitle:"), AppleRuntime.MakeNSString(title));
            AppleRuntime.objc_msgSend(window, AppleRuntime.Sel("center"));
            AppleRuntime.objc_msgSend(window, AppleRuntime.Sel("makeKeyAndOrderFront:"), nint.Zero);
            AppleRuntime.objc_msgSend(app, AppleRuntime.Sel("activateIgnoringOtherApps:"), (byte)1);
            AppleRuntime.objc_msgSend(app, AppleRuntime.Sel("finishLaunching"));
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }

        double scale = Native.SendDouble(window, AppleRuntime.Sel("backingScaleFactor"));
        if (scale <= 0) scale = 1.0;
        int pxW = (int)Math.Round(width * scale);
        int pxH = (int)Math.Round(height * scale);
        nint view = AppleRuntime.objc_msgSend(window, AppleRuntime.Sel("contentView"));
        Console.WriteLine($"[HEADFUL-WND] NSWindow=0x{window:X} contentView=0x{view:X} 点尺寸={width}x{height} scale={scale:F1} 像素={pxW}x{pxH}");
        return new AppKitHost(app, window, view, pxW, pxH, (float)scale);
    }

    /// <summary>在目标尺寸变化时更新窗口内容区（主线程调用）。</summary>
    /// <param name="width">新点宽。</param>
    /// <param name="height">新点高。</param>
    /// <returns>新的像素宽度与高度。</returns>
    public (int PixelW, int PixelH) ResizeContent(int width, int height)
    {
        var rect = new NsRect { X = 0, Y = 0, Width = width, Height = height };
        Native.SendSetContentSize(_window, AppleRuntime.Sel("setContentSize:"), rect);
        return ((int)Math.Round(width * Scale), (int)Math.Round(height * Scale));
    }

    /// <summary>泵一轮运行循环事件（主线程调用，非阻塞）。</summary>
    public void PumpOnce()
    {
        if (_disposed) return;
        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            if (_runLoopMode == nint.Zero)
            {
                _runLoopMode = AppleRuntime.objc_retain(AppleRuntime.MakeNSString("NSDefaultRunLoopMode"));
                _distantPast = AppleRuntime.objc_retain(AppleRuntime.objc_msgSend(
                    AppleRuntime.Class("NSDate"), AppleRuntime.Sel("distantPast")));
            }
            var ev = Native.SendNextEvent(_app, AppleRuntime.Sel("nextEventMatchingMask:untilDate:inMode:dequeue:"),
                unchecked((nuint)(~0UL)), _distantPast, _runLoopMode, 1);
            if (ev != nint.Zero)
                AppleRuntime.objc_msgSend(_app, AppleRuntime.Sel("sendEvent:"), ev);
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>窗口当前是否可见。</summary>
    public bool IsVisible => !_disposed && _window != nint.Zero
        && Native.SendBool(_window, AppleRuntime.Sel("isVisible")) != 0;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        nint pool = AppleRuntime.objc_autoreleasePoolPush();
        try
        {
            if (_window != nint.Zero)
            {
                AppleRuntime.objc_msgSend(_window, AppleRuntime.Sel("orderOut:"), nint.Zero);
                AppleRuntime.objc_release(_window);
                _window = nint.Zero;
            }
            if (_runLoopMode != nint.Zero) { AppleRuntime.objc_release(_runLoopMode); _runLoopMode = nint.Zero; }
            if (_distantPast != nint.Zero) { AppleRuntime.objc_release(_distantPast); _distantPast = nint.Zero; }
            _view = nint.Zero;
            _app = nint.Zero;
        }
        finally
        {
            AppleRuntime.objc_autoreleasePoolPop(pool);
        }
    }

    /// <summary>NSRect（4 × double，32 字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct NsRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    /// <summary>AppKit 窗口路径的自有 objc_msgSend 固定签名重载（含 NSRect 按值参数）。</summary>
    internal static partial class Native
    {
        [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
        internal static partial nint SendWindowInit(nint receiver, nint selector, NsRect contentRect,
            nuint styleMask, nuint backingType, byte deferFlag);

        [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
        internal static partial nint SendSetContentSize(nint receiver, nint selector, NsRect size);

        [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
        internal static partial nint SendNextEvent(nint receiver, nint selector, nuint mask, nint untilDate,
            nint mode, byte dequeue);

        [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
        internal static partial double SendDouble(nint receiver, nint selector);

        [LibraryImport("libobjc", EntryPoint = "objc_msgSend")]
        internal static partial byte SendBool(nint receiver, nint selector);
    }
}

/// <summary>把 AppKit 内容视图（NSView*）包装为 Metal 渲染器的 Pointer 渲染目标。</summary>
internal sealed class NsViewRenderTarget : IRenderTarget
{
    /// <summary>以视图句柄与像素尺寸构造渲染目标。</summary>
    /// <param name="view">内容视图指针（NSView*）。</param>
    /// <param name="width">渲染目标像素宽。</param>
    /// <param name="height">渲染目标像素高。</param>
    /// <param name="scale">渲染目标缩放系数。</param>
    public NsViewRenderTarget(nint view, int width, int height, float scale)
    {
        NativeHandle = view;
        Width = width;
        Height = height;
        Scale = scale;
    }

    /// <inheritdoc/>
    public RenderTargetType Type => RenderTargetType.Window;

    /// <inheritdoc/>
    public RenderHandleType HandleType => RenderHandleType.Pointer;

    /// <inheritdoc/>
    public object NativeHandle { get; }

    /// <inheritdoc/>
    public int Width { get; }

    /// <inheritdoc/>
    public int Height { get; }

    /// <inheritdoc/>
    public float Scale { get; }
}
