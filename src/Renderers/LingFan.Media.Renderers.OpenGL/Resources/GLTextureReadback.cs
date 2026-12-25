namespace LingFan.Media.Renderers.OpenGL;

/// <summary>NV12/P010 双平面纹理的 CPU 回读与紧凑布局打包。</summary>
internal static unsafe class GLTextureReadback
{
    private const uint GlPackAlignment = 0x0D05;
    private const uint GlReadFramebuffer = 0x8CA8;
    private const uint GlColorAttachment0 = 0x8CE0;
    private const uint GlRed = 0x1903;
    private const uint GlRg = 0x8227;
    private const uint GlUnsignedByte = 0x1401;
    private const uint GlUnsignedShort = 0x1403;

    internal static bool TryReadPlanes(
        OpenGLOffscreenDeviceContext context,
        (uint Id, int Width, int Height, bool P010, bool SingleChannel)[] planes,
        int frameWidth, int frameHeight, PixelFormat format,
        out SoftwareFrameResource? resource)
    {
        resource = null;
        if (planes.Length != 2 || frameWidth <= 0 || frameHeight <= 0 ||
            format is not (PixelFormat.NV12 or PixelFormat.P010)) return false;
        int bytesPerSample = format == PixelFormat.P010 ? 2 : 1;
        int yStride = checked(frameWidth * bytesPerSample);
        int uvStride = checked(planes[1].Width * bytesPerSample * (planes[1].SingleChannel ? 1 : 2));
        int yLength = checked(yStride * frameHeight);
        int uvHeight = (frameHeight + 1) / 2;
        int uvLength = checked(uvStride * uvHeight);
        var result = new SoftwareFrameResource(frameWidth, frameHeight, format, checked(yLength + uvLength));
        try
        {
            lock (context.GlAccessLock)
            lock (context.Lifetime.SyncRoot)
            {
                context.EnsureCreated();
                context.MakeCurrent();
                try
                {
                    GLNative.glPixelStorei(GlPackAlignment, 1);
                    ReadPlane(planes[0], yStride, result.Data.Span[..yLength]);
                    ReadPlane(planes[1], uvStride, result.Data.Span[yLength..]);
                }
                finally
                {
                    context.ReleaseCurrent();
                }
            }
            result.Stride = yStride;
            resource = result;
            return true;
        }
        catch (Exception)
        {
            result.Dispose();
            return false;
        }
    }

    private static void ReadPlane(
        (uint Id, int Width, int Height, bool P010, bool SingleChannel) plane,
        int stride, Span<byte> destination)
    {
        uint framebuffer = 0;
        GLNative.glGenFramebuffers(1, &framebuffer);
        try
        {
            GLNative.glBindFramebuffer(GlReadFramebuffer, framebuffer);
            GLNative.glFramebufferTexture2D(GlReadFramebuffer, GlColorAttachment0,
                GLNative.GlTexture2DConst, plane.Id, 0);
            if (GLNative.glCheckFramebufferStatus(GlReadFramebuffer) != 0x8CD5)
                throw new InvalidOperationException("OpenGL 纹理平面无法作为回读附件。");
            GLNative.glReadBuffer(GlColorAttachment0);
            uint format = plane.SingleChannel ? GlRed : GlRg;
            uint type = plane.P010 ? GlUnsignedShort : GlUnsignedByte;
            fixed (byte* pixels = destination)
                GLNative.glReadPixels(0, 0, plane.Width, plane.Height, format, type, pixels);
            if (GLNative.glGetError() != 0)
                throw new InvalidOperationException("OpenGL 纹理平面回读失败。");
        }
        finally
        {
            GLNative.glBindFramebuffer(GlReadFramebuffer, 0);
            GLNative.glDeleteFramebuffers(1, &framebuffer);
        }
    }
}
