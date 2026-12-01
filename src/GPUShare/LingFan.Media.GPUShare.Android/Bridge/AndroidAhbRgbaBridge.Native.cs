using System.Runtime.InteropServices;

namespace LingFan.Media.GPUShare.Android.Bridge;

// AndroidAhbRgbaBridge 的原生绑定职责段（部分类，按职责拆分，编译期等价）。
// EGL core（libEGL.so）/ GLES3（libGLESv3.so）/ AHardwareBuffer（libandroid.so）P/Invoke 声明集中于此。
public sealed unsafe partial class AndroidAhbRgbaBridge
{
    // EGL core（libEGL.so，Android 裸库）
    [LibraryImport("libEGL.so", EntryPoint = "eglGetDisplay")]
    private static partial nint EglGetDisplay(nint displayId);

    [LibraryImport("libEGL.so", EntryPoint = "eglInitialize")]
    private static partial int EglInitialize(nint display, int* major, int* minor);

    [LibraryImport("libEGL.so", EntryPoint = "eglTerminate")]
    private static partial int EglTerminate(nint display);

    [LibraryImport("libEGL.so", EntryPoint = "eglGetProcAddress", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint EglGetProcAddress(string procname);

    [LibraryImport("libEGL.so", EntryPoint = "eglChooseConfig")]
    private static partial int EglChooseConfig(nint display, int* attribList, nint* configs, int configSize, int* numConfig);

    [LibraryImport("libEGL.so", EntryPoint = "eglBindAPI")]
    private static partial int EglBindApi(nint api);

    [LibraryImport("libEGL.so", EntryPoint = "eglCreateContext")]
    private static partial nint EglCreateContext(nint display, nint config, nint shareContext, int* attribList);

    [LibraryImport("libEGL.so", EntryPoint = "eglCreatePbufferSurface")]
    private static partial nint EglCreatePbufferSurface(nint display, nint config, int* attribList);

    [LibraryImport("libEGL.so", EntryPoint = "eglMakeCurrent")]
    private static partial int EglMakeCurrent(nint display, nint draw, nint read, nint context);

    [LibraryImport("libEGL.so", EntryPoint = "eglGetCurrentContext")]
    private static partial nint EglGetCurrentContext();

    [LibraryImport("libEGL.so", EntryPoint = "eglDestroyContext")]
    private static partial int EglDestroyContext(nint display, nint context);

    [LibraryImport("libEGL.so", EntryPoint = "eglDestroySurface")]
    private static partial int EglDestroySurface(nint display, nint surface);

    [LibraryImport("libEGL.so", EntryPoint = "eglGetError")]
    private static partial uint EglGetError();

    // GLES core（libGLESv2.so）
    [LibraryImport("libGLESv2.so", EntryPoint = "glGetError")]
    private static partial uint GlGetError();

    [LibraryImport("libGLESv2.so", EntryPoint = "glGenTextures")]
    private static partial void GlGenTextures(int n, uint* textures);

    [LibraryImport("libGLESv2.so", EntryPoint = "glDeleteTextures")]
    private static partial void GlDeleteTextures(int n, uint* textures);

    [LibraryImport("libGLESv2.so", EntryPoint = "glGenBuffers")]
    private static partial void GlGenBuffers(int n, uint* buffers);

    [LibraryImport("libGLESv2.so", EntryPoint = "glDeleteBuffers")]
    private static partial void GlDeleteBuffers(int n, uint* buffers);

    [LibraryImport("libGLESv2.so", EntryPoint = "glBindBuffer")]
    private static partial void GlBindBuffer(uint target, uint buffer);

    [LibraryImport("libGLESv2.so", EntryPoint = "glBufferData")]
    private static partial void GlBufferData(uint target, nint size, float* data, uint usage);

    [LibraryImport("libGLESv2.so", EntryPoint = "glEnableVertexAttribArray")]
    private static partial void GlEnableVertexAttribArray(uint index);

    [LibraryImport("libGLESv2.so", EntryPoint = "glVertexAttribPointer")]
    private static partial void GlVertexAttribPointer(uint index, int size, uint type, byte normalized, int stride, nint pointer);

    [LibraryImport("libGLESv2.so", EntryPoint = "glGetAttribLocation", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GlGetAttribLocation(uint program, string name);

    [LibraryImport("libGLESv2.so", EntryPoint = "glBindTexture")]
    private static partial void GlBindTexture(uint target, uint texture);

    [LibraryImport("libGLESv2.so", EntryPoint = "glTexParameteri")]
    private static partial void GlTexParameteri(uint target, uint pname, int param);

    [LibraryImport("libGLESv2.so", EntryPoint = "glActiveTexture")]
    private static partial void GlActiveTexture(uint texture);

    [LibraryImport("libGLESv2.so", EntryPoint = "glGenFramebuffers")]
    private static partial void GlGenFramebuffers(int n, uint* framebuffers);

    [LibraryImport("libGLESv2.so", EntryPoint = "glDeleteFramebuffers")]
    private static partial void GlDeleteFramebuffers(int n, uint* framebuffers);

    [LibraryImport("libGLESv2.so", EntryPoint = "glBindFramebuffer")]
    private static partial void GlBindFramebuffer(uint target, uint framebuffer);

    [LibraryImport("libGLESv2.so", EntryPoint = "glFramebufferTexture2D")]
    private static partial void GlFramebufferTexture2D(uint target, uint attachment, uint textarget, uint texture, int level);

    [LibraryImport("libGLESv2.so", EntryPoint = "glCheckFramebufferStatus")]
    private static partial uint GlCheckFramebufferStatus(uint target);

    [LibraryImport("libGLESv2.so", EntryPoint = "glViewport")]
    private static partial void GlViewport(int x, int y, int width, int height);

    [LibraryImport("libGLESv2.so", EntryPoint = "glDrawArrays")]
    private static partial void GlDrawArrays(uint mode, int first, int count);

    [LibraryImport("libGLESv2.so", EntryPoint = "glFinish")]
    private static partial void GlFinish();

    [LibraryImport("libGLESv2.so", EntryPoint = "glUseProgram")]
    private static partial void GlUseProgram(uint program);

    [LibraryImport("libGLESv2.so", EntryPoint = "glUniformMatrix4fv")]
    private static partial void GlUniformMatrix4Fv(int location, int count, byte transpose, float* value);

    [LibraryImport("libGLESv2.so", EntryPoint = "glUniform1i")]
    private static partial void GlUniform1I(int location, int v0);

    [LibraryImport("libGLESv2.so", EntryPoint = "glCreateShader")]
    private static partial uint GlCreateShader(uint type);

    [LibraryImport("libGLESv2.so", EntryPoint = "glShaderSource")]
    private static partial void GlShaderSource(uint shader, int count, nint* @string, int* length);

    [LibraryImport("libGLESv2.so", EntryPoint = "glCompileShader")]
    private static partial void GlCompileShader(uint shader);

    [LibraryImport("libGLESv2.so", EntryPoint = "glGetShaderiv")]
    private static partial void GlGetShaderIv(uint shader, uint pname, int* parameters);

    [LibraryImport("libGLESv2.so", EntryPoint = "glDeleteShader")]
    private static partial void GlDeleteShader(uint shader);

    [LibraryImport("libGLESv2.so", EntryPoint = "glCreateProgram")]
    private static partial uint GlCreateProgram();

    [LibraryImport("libGLESv2.so", EntryPoint = "glAttachShader")]
    private static partial void GlAttachShader(uint program, uint shader);

    [LibraryImport("libGLESv2.so", EntryPoint = "glLinkProgram")]
    private static partial void GlLinkProgram(uint program);

    [LibraryImport("libGLESv2.so", EntryPoint = "glGetProgramiv")]
    private static partial void GlGetProgramIv(uint program, uint pname, int* parameters);

    [LibraryImport("libGLESv2.so", EntryPoint = "glGetUniformLocation", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int GlGetUniformLocation(uint program, string name);

    [LibraryImport("libGLESv2.so", EntryPoint = "glDeleteProgram")]
    private static partial void GlDeleteProgram(uint program);

    // AHardwareBuffer（libandroid.so）
    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_allocate")]
    private static partial int AHardwareBufferAllocate(AHardwareBufferDesc* desc, nint* outBuffer);

    [LibraryImport("libandroid.so", EntryPoint = "AHardwareBuffer_release")]
    private static partial void AHardwareBufferRelease(nint buffer);

    // GLSL 硬性要求：#version 必须是源码绝对第一行（列 0、无前导空白），否则驱动忽略->默认按 ES 1.00 编译，
    // 导致 gl_VertexIndex undeclared、samplerExternalOES 扩展名错配。故用字符串拼接而非原始字面量（后者会残留缩进空格）。
    // 采用 Android 最稳的 GLES 2.0 / ES 1.00 范式（ExoPlayer/Grafika 同款）：全屏 quad 走顶点属性，不依赖 gl_VertexIndex（GLES3-only）。
    // 省略 #version 即默认 ES 1.00；samplerExternalOES 在 ES 1.00 下用 GL_OES_EGL_image_external 扩展（非 _essl3）。
    private const string VertexSource =
        "attribute vec2 aPos;\n"
      + "attribute vec2 aUV;\n"
      + "uniform mat4 uTexTransform;\n"
      + "varying vec2 vUV;\n"
      + "void main() {\n"
      + "    vUV = (uTexTransform * vec4(aUV, 0.0, 1.0)).xy;\n"
      // aPos 已是 NDC [-1,1]（VBO 注释同款），直传 gl_Position。
      // 误写 aPos*2.0-1.0 会把 quad 放大 3 倍 -> 可见区只剩中央 1/3 裁切放大。
      + "    gl_Position = vec4(aPos, 0.0, 1.0);\n"
      + "}\n";

    private const string FragmentSource =
        "#extension GL_OES_EGL_image_external : require\n"
      + "precision mediump float;\n"
      + "uniform samplerExternalOES uTex;\n"
      + "varying vec2 vUV;\n"
      + "void main() {\n"
      + "    gl_FragColor = texture2D(uTex, vUV);\n"
      + "}\n";
}
