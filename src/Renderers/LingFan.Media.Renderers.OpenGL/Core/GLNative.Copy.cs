namespace LingFan.Media.Renderers.OpenGL;

/// <summary>帧缓冲复制所需的 GL 3.0+ 绑定，统一由 LoadModern 解析。</summary>
internal static unsafe partial class GLNative
{
    private static delegate* unmanaged<int, uint*, void> _glGenFramebuffers;
    private static delegate* unmanaged<int, uint*, void> _glDeleteFramebuffers;
    private static delegate* unmanaged<uint, uint, void> _glBindFramebuffer;
    private static delegate* unmanaged<uint, uint, uint, uint, int, void> _glFramebufferTexture2D;
    private static delegate* unmanaged<uint, uint> _glCheckFramebufferStatus;

    internal static void LoadCopyFunctions()
    {
        _glGenFramebuffers = (delegate* unmanaged<int, uint*, void>)GetProcAddress("glGenFramebuffers");
        _glDeleteFramebuffers = (delegate* unmanaged<int, uint*, void>)GetProcAddress("glDeleteFramebuffers");
        _glBindFramebuffer = (delegate* unmanaged<uint, uint, void>)GetProcAddress("glBindFramebuffer");
        _glFramebufferTexture2D = (delegate* unmanaged<uint, uint, uint, uint, int, void>)GetProcAddress("glFramebufferTexture2D");
        _glCheckFramebufferStatus = (delegate* unmanaged<uint, uint>)GetProcAddress("glCheckFramebufferStatus");
        if (_glGenFramebuffers == null || _glDeleteFramebuffers == null || _glBindFramebuffer == null ||
            _glFramebufferTexture2D == null || _glCheckFramebufferStatus == null)
            throw new InvalidOperationException("OpenGL 帧缓冲复制函数不可用。");
    }

    internal static void glGenFramebuffers(int n, uint* framebuffers)
    {
        EnsureModern();
        _glGenFramebuffers(n, framebuffers);
    }

    internal static void glDeleteFramebuffers(int n, uint* framebuffers)
    {
        EnsureModern();
        _glDeleteFramebuffers(n, framebuffers);
    }

    internal static void glBindFramebuffer(uint target, uint framebuffer)
    {
        EnsureModern();
        _glBindFramebuffer(target, framebuffer);
    }

    internal static void glFramebufferTexture2D(uint target, uint attachment, uint textureTarget, uint texture, int level)
    {
        EnsureModern();
        _glFramebufferTexture2D(target, attachment, textureTarget, texture, level);
    }

    internal static uint glCheckFramebufferStatus(uint target)
    {
        EnsureModern();
        return _glCheckFramebufferStatus(target);
    }

    [System.Runtime.InteropServices.LibraryImport("GL")]
    internal static partial void glReadBuffer(uint source);

    [System.Runtime.InteropServices.LibraryImport("GL")]
    internal static partial uint glGetError();

    [System.Runtime.InteropServices.LibraryImport("GL")]
    internal static partial void glCopyTexSubImage2D(
        uint target, int level, int xoffset, int yoffset, int x, int y, int width, int height);

    [System.Runtime.InteropServices.LibraryImport("GL")]
    internal static partial void glReadPixels(int x, int y, int width, int height,
        uint format, uint type, void* pixels);
}
