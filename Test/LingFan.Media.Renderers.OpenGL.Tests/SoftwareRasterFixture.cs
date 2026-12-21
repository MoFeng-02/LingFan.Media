using LingFan.Media.Extensions;
using LingFan.Media.Renderers.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>
/// 单个测试的完整装置：X11 显示连接 + 窗口 + DI 装配的 OpenGL 渲染器。
/// 每个测试独立创建与释放（无共享态）；Present/Clear/回读均在同一线程。
/// </summary>
internal sealed class SoftwareRasterFixture : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly IVideoRenderer _renderer;

    /// <summary>X11 显示连接。</summary>
    public nint Display { get; }

    /// <summary>测试窗口（已映射，无窗口管理器遮挡）。</summary>
    public nint Window { get; }

    /// <summary>窗口宽度（像素）。</summary>
    public int Width { get; }

    /// <summary>窗口高度（像素）。</summary>
    public int Height { get; }

    private SoftwareRasterFixture(nint display, nint window, int width, int height,
        ServiceProvider services, IVideoRenderer renderer)
    {
        Display = display;
        Window = window;
        Width = width;
        Height = height;
        _services = services;
        _renderer = renderer;
    }

    /// <summary>
    /// 创建装置：打开显示、建窗口、装配渲染器并 Attach。
    /// 环境开关已置 1 时显示连接失败直接抛异常（不允许静默跳过）。
    /// </summary>
    /// <param name="width">窗口宽度。</param>
    /// <param name="height">窗口高度。</param>
    /// <param name="ct">测试取消令牌。</param>
    public static async Task<SoftwareRasterFixture> CreateAsync(int width, int height, CancellationToken ct)
    {
        SoftwareRasterEnvironment.RequireSoftwareRaster();

        nint display = X11Native.XOpenDisplay(0);
        if (display == 0)
            throw new InvalidOperationException(
                "XOpenDisplay 失败：软件光栅测试已开启但无法连接 X 显示（检查 DISPLAY 与 Xvfb）。");

        nint window = 0;
        ServiceProvider? services = null;
        try
        {
            nint root = X11Native.XDefaultRootWindow(display);
            window = X11Native.XCreateSimpleWindow(display, root, 0, 0, (uint)width, (uint)height, 0, 0, 0);
            X11Native.XMapWindow(display, window);
            X11Native.XSync(display, 0);

            var collection = new ServiceCollection();
            collection.AddLingFanMedia().AddOpenGLRenderer();
            ServiceProvider provider = collection.BuildServiceProvider();
            services = provider;

            IVideoRenderer renderer = provider.GetRequiredService<OpenGLRendererFactory>().Create();
            renderer.Attach(new X11RenderTarget(new X11WindowHandle(display, window), width, height));
            await renderer.InitializeAsync(ct);

            return new SoftwareRasterFixture(display, window, width, height, provider, renderer);
        }
        catch
        {
            if (window != 0) X11Native.XDestroyWindow(display, window);
            X11Native.XCloseDisplay(display);
            services?.Dispose();
            throw;
        }
    }

    /// <summary>呈现一帧（同步消费，返回后帧即可释放）。</summary>
    /// <param name="frame">待呈现帧。</param>
    public void Present(VideoFrame frame) => _renderer.Present(frame);

    /// <summary>清除画面为黑。</summary>
    public void Clear() => _renderer.Clear();

    /// <summary>
    /// 回读窗口上单个像素的 RGB。XGetImage 取 1x1 区域，XGetPixel 按
    /// Xvfb 24 位 TrueColor 默认视觉（red_mask=0xFF0000）解出 0xRRGGBB。
    /// </summary>
    /// <param name="x">像素横坐标。</param>
    /// <param name="y">像素纵坐标（top-left 原点）。</param>
    public (int R, int G, int B) ReadPixel(int x, int y)
    {
        X11Native.XSync(Display, 0);
        nint image = X11Native.XGetImage(Display, Window, x, y, 1, 1, X11Native.AllPlanes, X11Native.ZPixmap);
        if (image == 0)
            throw new InvalidOperationException($"XGetImage 失败（{x},{y}）。");
        try
        {
            nuint pixel = X11Native.XGetPixel(image, 0, 0);
            return ((int)((pixel >> 16) & 0xFF), (int)((pixel >> 8) & 0xFF), (int)(pixel & 0xFF));
        }
        finally
        {
            X11Native.XDestroyImage(image);
        }
    }

    /// <summary>释放渲染器、窗口与显示连接。</summary>
    public async ValueTask DisposeAsync()
    {
        await _renderer.DisposeAsync();
        X11Native.XDestroyWindow(Display, Window);
        X11Native.XCloseDisplay(Display);
        _services.Dispose();
    }
}
