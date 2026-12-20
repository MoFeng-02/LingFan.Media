using System.Runtime.InteropServices;

namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>
/// 测试用最小 X11 客户端绑定：建窗口供渲染器 Attach，XGetImage/XGetPixel 回读上屏像素。
/// 仅 Linux 调用；声明全平台可编译，非 Linux 运行时不会执行。
/// </summary>
internal static partial class X11Native
{
    private const string Lib = "libX11.so.6";

    /// <summary>ZPixmap 格式（XGetImage 的 format 参数）。</summary>
    public const int ZPixmap = 2;

    /// <summary>全平面掩码（XGetImage 的 plane_mask 参数）。</summary>
    public static readonly nuint AllPlanes = nuint.MaxValue;

    [LibraryImport(Lib)]
    public static partial nint XOpenDisplay(nint displayName);

    [LibraryImport(Lib)]
    public static partial int XCloseDisplay(nint display);

    [LibraryImport(Lib)]
    public static partial nint XDefaultRootWindow(nint display);

    [LibraryImport(Lib)]
    public static partial nint XCreateSimpleWindow(
        nint display, nint parent, int x, int y,
        uint width, uint height, uint borderWidth, nuint border, nuint background);

    [LibraryImport(Lib)]
    public static partial int XMapWindow(nint display, nint window);

    [LibraryImport(Lib)]
    public static partial int XDestroyWindow(nint display, nint window);

    [LibraryImport(Lib)]
    public static partial int XSync(nint display, int discard);

    [LibraryImport(Lib)]
    public static partial nint XGetImage(
        nint display, nint drawable, int x, int y,
        uint width, uint height, nuint planeMask, int format);

    [LibraryImport(Lib)]
    public static partial nuint XGetPixel(nint ximage, int x, int y);

    [LibraryImport(Lib)]
    public static partial int XDestroyImage(nint ximage);
}
