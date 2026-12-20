using LingFan.Media.Renderers.Shared;

namespace LingFan.Media.Renderers.OpenGL.Tests;

/// <summary>
/// 包 X11WindowHandle 的最小 IRenderTarget（HandleType=Pointer），供渲染器 Attach。
/// </summary>
internal sealed class X11RenderTarget : IRenderTarget
{
    private readonly X11WindowHandle _handle;

    /// <summary>初始化渲染目标。</summary>
    /// <param name="handle">X11 Display + Window 句柄。</param>
    /// <param name="width">目标宽度（像素）。</param>
    /// <param name="height">目标高度（像素）。</param>
    public X11RenderTarget(X11WindowHandle handle, int width, int height)
    {
        _handle = handle;
        Width = width;
        Height = height;
    }

    /// <inheritdoc />
    public RenderTargetType Type => RenderTargetType.Window;

    /// <inheritdoc />
    public RenderHandleType HandleType => RenderHandleType.Pointer;

    /// <inheritdoc />
    public object NativeHandle => _handle;

    /// <inheritdoc />
    public int Width { get; }

    /// <inheritdoc />
    public int Height { get; }

    /// <inheritdoc />
    public float Scale => 1.0f;
}
