using System;
using System.Collections.Generic;

namespace LingFan.Media.Renderers.OpenGL;

/// <summary>在共享离屏上下文内逐平面复制 GL 纹理，返回的纹理不引用 EGLImage。</summary>
internal static unsafe class GLTextureCopier
{
    private const int GlReadFramebuffer = 0x8CA8;
    private const int GlFramebuffer = 0x8D40;
    private const int GlColorAttachment0 = 0x8CE0;
    private const int GlReadBuffer = 0x0C02;
    private const int GlR8 = 0x8229;
    private const int GlRg8 = 0x822B;
    private const int GlR16 = 0x822A;
    private const int GlRg16 = 0x822C;
    private const int GlRed = 0x1903;
    private const int GlRg = 0x8227;
    private const int GlUnsignedByte = 0x1401;
    private const int GlUnsignedShort = 0x1403;
    private const int GlTextureMinFilter = 0x2801;
    private const int GlTextureMagFilter = 0x2800;
    private const int GlTextureWrapS = 0x2802;
    private const int GlTextureWrapT = 0x2803;
    private const int GlLinear = 0x2601;
    private const int GlClampToEdge = 0x812F;

    internal static bool TryCopyPlanes(
        OpenGLOffscreenDeviceContext context,
        (uint Id, int Width, int Height, bool P010, bool SingleChannel)[] planes,
        out uint[] copies)
    {
        copies = [];
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(planes);
        if (planes.Length == 0 || planes.Any(p => p.Id == 0)) return false;

        lock (context.GlAccessLock)
        lock (context.Lifetime.SyncRoot)
        {
            context.EnsureCreated();
            context.MakeCurrent();
            var created = new List<uint>();
            try
            {
                foreach (var plane in planes)
                {
                    if (!TryCopyPlane(plane, out uint destination)) return false;
                    created.Add(destination);
                }
                copies = [.. created];
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (copies.Length == 0) DeleteCopies(created);
                context.ReleaseCurrent();
            }
        }
    }

    private static bool TryCopyPlane(
        (uint Id, int Width, int Height, bool P010, bool SingleChannel) plane,
        out uint destination)
    {
        // 只采用 GL 3.0+ FBO 与 GL 1.1 纹理复制，离屏上下文保证该能力。
        // 驱动不接受导入纹理作 FBO 附件时返回失败，不伪造 CPU 或 GPU 副本。
        destination = 0;
        fixed (uint* created = &destination)
            GLNative.glGenTextures(1, created);
        GLNative.glBindTexture(GLNative.GlTexture2DConst, destination);
        int internalFormat = plane.P010
            ? plane.SingleChannel ? GlR16 : GlRg16
            : plane.SingleChannel ? GlR8 : GlRg8;
        int externalFormat = plane.SingleChannel ? GlRed : GlRg;
        int type = plane.P010 ? GlUnsignedShort : GlUnsignedByte;
        GLNative.glTexImage2D(GLNative.GlTexture2DConst, 0, internalFormat,
            plane.Width, plane.Height, 0, (uint)externalFormat, (uint)type, null);
        SetParameters();
        if (GLNative.glGetError() != 0)
        {
            DeleteTexture(destination);
            destination = 0;
            return false;
        }

        uint framebuffer = 0;
        GLNative.glGenFramebuffers(1, &framebuffer);
        try
        {
            GLNative.glBindFramebuffer(GlFramebuffer, framebuffer);
            GLNative.glFramebufferTexture2D(GlFramebuffer, GlColorAttachment0,
                GLNative.GlTexture2DConst, plane.Id, 0);
            if (GLNative.glCheckFramebufferStatus(GlFramebuffer) != 0x8CD5)
            {
                DeleteTexture(destination);
                destination = 0;
                return false;
            }
            GLNative.glReadBuffer(GlColorAttachment0);
            GLNative.glBindTexture(GLNative.GlTexture2DConst, destination);
            GLNative.glCopyTexSubImage2D(GLNative.GlTexture2DConst, 0, 0, 0, 0, 0,
                plane.Width, plane.Height);
            bool success = GLNative.glGetError() == 0;
            if (!success)
            {
                DeleteTexture(destination);
                destination = 0;
            }
            return success;
        }
        finally
        {
            GLNative.glBindFramebuffer(GlFramebuffer, 0);
            GLNative.glDeleteFramebuffers(1, &framebuffer);
        }
    }

    private static void SetParameters()
    {
        GLNative.glTexParameteri(GLNative.GlTexture2DConst, GlTextureMinFilter, GlLinear);
        GLNative.glTexParameteri(GLNative.GlTexture2DConst, GlTextureMagFilter, GlLinear);
        GLNative.glTexParameteri(GLNative.GlTexture2DConst, GlTextureWrapS, GlClampToEdge);
        GLNative.glTexParameteri(GLNative.GlTexture2DConst, GlTextureWrapT, GlClampToEdge);
    }

    private static void DeleteTexture(uint texture)
        => GLNative.glDeleteTextures(1, &texture);

    private static void DeleteCopies(IEnumerable<uint> textures)
    {
        foreach (uint texture in textures)
        {
            uint value = texture;
            GLNative.glDeleteTextures(1, &value);
        }
    }
}
