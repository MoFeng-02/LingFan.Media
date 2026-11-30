using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Android.Graphics;       // SurfaceTexture / Surface
using Android.Views;
using LingFan.Media.GPUShare.Android.Egl; // EglImageInterop.EglImagePreservedKhr（EGL_KHR_image_base 唯一真源）
// Microsoft.Extensions.Logging / LingFan.Media.Abstractions 由 GlobalUsings 全局引入；
// AndroidHardwareBufferFrameResource 位于父命名空间 LingFan.Media.GPUShare.Android，自动解析。

namespace LingFan.Media.GPUShare.Android.Bridge;

/// <summary>
/// Android GLES/EGL 桥接：把 MediaCodec 经 <see cref="SurfaceTexture"/> 产出的 OES 外部纹理
/// （驱动已在 GPU 内完成 YUV->RGB 色彩转换）渲染进 <b>RGBA AHardwareBuffer</b>，再交渲染侧
/// 以「普通 RGBA 纹理」经 RGBA->RGBA blit 采样上屏（Adreno 兼容、不崩）。
/// </summary>
/// <remarks>
/// <para><b>为何绕开 YCbCr 采样</b>：Adreno（Android 12）对「MediaCodec 产出的 YUV AHB + Vulkan
/// <c>VkSamplerYcbcrConversion</c> 采样」报缺
/// <c>VK_FORMAT_FEATURE_SAMPLED_IMAGE_YCBCR_CONVERSION_BIT</c>，驱动走未定义行为 -> 进程级原生崩溃。
/// 业界零拷贝范式（ExoPlayer / Chromium）从不让 Vulkan 直接 YCbCr 采样 AHB，而是让 GL 在 GPU 内做
/// YUV->RGB 再产 RGBA AHB；本桥接即此范式：MediaCodec->SurfaceTexture(OES 外部纹理)->GL 渲染进 RGBA AHB->Vulkan。</para>
/// <para><b>零 CPU 像素拷贝</b>：从解码到上屏全程 GPU；AHB 为唯一跨 API 媒介（解码侧 GL 写、渲染侧 Vulkan 读）。</para>
/// <para><b>EGL 上下文归属（本类最关键契约）</b>：EGL 规范要求一个上下文同一时刻只被一个线程持有。
/// 本类改为 <b>专用常驻 GL 线程</b>独占该 EGL 上下文：<see cref="Initialize"/> 在 GL 线程上
/// 建上下文并<b>永不释放</b>；<see cref="ConvertLatest"/> 仅把「闩帧+渲染进 AHB」工作经 GL 线程串行化执行、
/// 调用方线程阻塞等结果。上下文永不离其 owner 线程 -> 彻底消除「调用线程随 .NET 续体迁移导致上下文跨线程
/// make/break 竞态、Adreno 每线程 GL 状态未就绪即原生空指针」的非确定性崩溃。</para>
/// <para><b>绑定来源</b>：EGL/GLES 经 <c>[LibraryImport]</c> 直连 <c>libEGL.so</c> / <c>libGLESv2.so</c>（Android 裸库名，
/// 与 Renderers.OpenGLES 的 <c>GlesNative</c> 同范式）；AHardwareBuffer 经 <c>libandroid.so</c>。属图形底层原语
/// （非媒体 API），AOT 源生成、零反射（Android 后端媒体 API 走托管绑定，
/// 仅图形原语例外，与解码器既有 <c>AHardwareBuffer_fromHardwareBuffer</c> carve-out 一致）。</para>
/// <para><b>归属</b>：GPUShare.Android（仅 net10.0-android 资产，依赖 Android 托管绑定）——解码侧 GLES/EGL->AHB 的
/// GPU 胶水；仅依赖 Abstractions（<c>AndroidHardwareBufferFrameResource</c> 为同程序集中性帧 DTO），不引用任何 Renderer，依赖倒置合规。</para>
/// </remarks>
public sealed unsafe partial class AndroidAhbRgbaBridge : IDisposable
{
    // EGL 常量
    private const nint EglNoContext = 0;
    private const nint EglDefaultDisplay = 0;
    private const int EglOpenglEsApi = 0x30A0;
    private const int EglContextClientVersion = 0x3098;
    private const int EglSurfaceType = 0x3033;
    private const int EglPbufferBit = 0x0001;
    private const int EglRenderableType = 0x3040;
    private const int EglOpenglEs3Bit = 0x00000040;
    private const int EglOpenglEs2Bit = 0x00000004;
    private const int EglRedSize = 0x3024;
    private const int EglGreenSize = 0x3023;
    private const int EglBlueSize = 0x3022;
    private const int EglAlphaSize = 0x3021;
    private const int EglNone = 0x3038;
    private const int EglWidth = 0x3057;
    private const int EglHeight = 0x3056;
    private const int EglNativeBufferAndroid = 0x3140;       // EGL_NATIVE_BUFFER_ANDROID
    // EglImagePreservedKhr 已收敛至 Egl/EglImageInterop.cs（同程序集 internal），本文件不再复刻定义。

    // GLES 常量
    private const uint GlTextureExternalOes = 0x8D65;
    private const uint GlFramebuffer = 0x8D40;
    private const uint GlColorAttachment0 = 0x8CE0;
    private const uint GlFramebufferComplete = 0x8CD5;
    private const uint GlTriangles = 0x0004;
    private const uint GlTexture2D = 0x0DE1;
    private const uint GlTextureMinFilter = 0x2801;
    private const uint GlTextureMagFilter = 0x2800;
    private const uint GlTextureWrapS = 0x2802;
    private const uint GlTextureWrapT = 0x2803;
    private const uint GlClampToEdge = 0x812F;
    private const uint GlLinear = 0x2601;
    private const uint GlVertexShader = 0x8B31;
    private const uint GlFragmentShader = 0x8B30;
    private const uint GlCompileStatus = 0x8B81;
    private const uint GlLinkStatus = 0x8B82;
    private const uint GlTexture0 = 0x84C0;
    private const uint GlRgba = 0x1908;
    private const uint GlArrayBuffer = 0x8892;
    private const uint GlStaticDraw = 0x88E4;
    private const uint GlFloat = 0x1406;
    private const uint GlTriangleStrip = 0x0005;

    // AHardwareBuffer 常量
    private const uint AhbFormatR8G8B8A8Unorm = 1; // AHARDWAREBUFFER_FORMAT_R8G8B8A8_UNORM
    private const ulong AhbUsageGpuSampledImage = 1UL << 8;
    private const ulong AhbUsageGpuFramebuffer = 1UL << 9;

    private readonly ILogger? _logger;
    private readonly int _width;
    private readonly int _height;

    // EGL/GLES 对象全部在专用 GL 线程上创建并使用，永不在其他线程触碰。
    private nint _eglDisplay;
    private nint _eglContext;
    private nint _eglSurface;
    private volatile bool _initialized;

    private uint _oesTex;          // SurfaceTexture 绑定的 OES 外部纹理
    private SurfaceTexture? _surfaceTexture;
    private Surface? _surface;

    private uint _program;
    private int _uTexTransform;
    private int _uTex;
    private uint _vbo;            // 全屏 quad 顶点缓冲（pos.xy + uv.xy 交错）
    private int _aPosLoc;        // 属性 aPos 位置
    private int _aUvLoc;         // 属性 aUV 位置

    private uint _scratchTex;      // 每帧重绑 EGLImage（AHB）的 GL 纹理
    private uint _fbo;            // FBO（附着 scratchTex）

    // AHB 不做环形缓冲池：每帧 allocate + 一次性 EGLImage 是 Adreno 上唯一稳定形态——
    // EGLImage 与 Vulkan import 并存、或同一 AHB 二次 CreateImage，均触发驱动故障。
    // 直采架构下桥接层无 Vulkan 队列提交，池化收益不抵驱动兼容代价。

    // 扩展函数（运行时经 eglGetProcAddress 解析，AOT 友好 delegate*）。
    private delegate* unmanaged[Cdecl]<nint, nint> _eglGetNativeClientBufferAndroid = null;
    private delegate* unmanaged[Cdecl]<nint, nint, uint, nint, nint, nint> _eglCreateImageKhr = null;
    private delegate* unmanaged[Cdecl]<nint, nint, uint> _eglDestroyImageKhr = null;
    private delegate* unmanaged[Cdecl]<uint, nint, void> _glEglImageTargetTexture2Does = null;

    // 专用 GL 线程与跨线程产帧队列
    private Thread? _glThread;
    private readonly ManualResetEvent _initDone = new(false);   // GL 线程建上下文完成后置位
    private readonly ManualResetEvent _workSignal = new(false); // 有产帧/停止请求时唤醒 GL 线程
    private readonly ConcurrentQueue<FrameRequest> _requestQueue = new();
    private Exception? _initError;
    private bool _disposed;

    // ConvertLatest 等待上限：正常产帧往返（闩帧+AHB 分配+渲染+glFinish）远小于 1s；2s 与 MediaPlayer
    // 的管线等待（PipelineTaskWait）对齐。超时仅发生在 GL 线程死亡/设备级停摆——返回 0 兜底而非
    // 永久挂死解码线程（挂死会令 DisposeAsync 2s 放行后残留活跃任务拖累后续播放会话）。
    private static readonly TimeSpan ConvertLatestTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 跨线程产帧请求：GL 线程消费后通过 <see cref="FrameRequest.Tcs"/> 回传 AHB 指针。
    /// </summary>
    /// <remarks>
    /// <para><b>AHB 移交仲裁（<see cref="Handover"/>，单 int 原子裁决）</b>：等待方可能超时放弃，
    /// 而 GL 线程稍后才完成产帧——产物归属必须恰好一人，否则孤儿 AHB 泄漏 gralloc。
    /// 0=未决；1=GL 已发布移交（等待方接管）；2=等待方已超时放弃（GL 发布时自回收）。
    /// GL 侧 <c>Interlocked.Exchange(1)</c>、等待方超时 <c>Interlocked.CompareExchange(2, 0)</c>：
    /// 原子性保证「先放弃后发布 / 先发布后放弃」两个时序交叉都恰好由一方回收。</para>
    /// </remarks>
    private sealed class FrameRequest
    {
        public nint Result;      // 仅 GL 线程写入；Handover=1 后等待方读取
        public bool IsStop;
        public int Handover;     // 0=未决 1=已移交等待方 2=等待方已放弃（GL 自回收）
        public readonly System.Threading.Tasks.TaskCompletionSource<nint> Tcs = new();
    }

    /// <summary>创建桥接（不启动 GL 线程；须随后调用 <see cref="Initialize"/>）。</summary>
    /// <param name="width">AHB 渲染目标宽度（像素）；小于等于0 回落 1920。</param>
    /// <param name="height">AHB 渲染目标高度（像素）；小于等于0 回落 1080。</param>
    /// <param name="logger">可选日志记录器。</param>
    public AndroidAhbRgbaBridge(int width, int height, ILogger? logger)
    {
        _width = width > 0 ? width : 1920;
        _height = height > 0 ? height : 1080;
        _logger = logger;
    }

    /// <summary>桥接产出 Surface（供 MediaCodec 配置为输出目标）。</summary>
    public Surface? OutputSurface => _surface;

    /// <summary>桥接配置的帧尺寸（AHB 渲染目标尺寸）。</summary>
    public int FrameWidth => _width;
    /// <summary>桥接配置的帧高度（AHB 渲染目标尺寸）。</summary>
    public int FrameHeight => _height;

    /// <summary>
    /// 启动专用 GL 线程并在其上建立 EGL/GLES 上下文、OES 纹理、SurfaceTexture 与渲染管线；失败抛
    /// <see cref="NotSupportedException"/>（调用方据此回退 ByteBuffer CPU 路径）。
    /// 关键：GL 线程建完上下文后<b>常驻持有、永不释放</b>，所有 GL 工作仅在该线程执行。
    /// </summary>
    public void Initialize()
    {
        if (_initialized) return;

        _glThread = new Thread(GlThreadEntry)
        {
            IsBackground = true,
            Name = "LFM-AHB-GL",
        };
        _glThread.Start();
        _initDone.WaitOne();

        if (_initError is not null)
            throw new NotSupportedException($"[ANDROID-AHB] GL 线程初始化失败：{_initError.Message}");

        _logger?.LogInformation(
            "[ANDROID-AHB] GLES/EGL 桥接就绪（专用 GL 线程 #{Tid}）：EGLDisplay=0x{Disp} OES纹理={Oes} SurfaceTexture+Surface 已建，{W}x{H} RGBA AHB 输出路径。",
            _glThread.ManagedThreadId, (ulong)_eglDisplay, _oesTex, _width, _height);
    }

    /// <summary>GL 线程入口：建上下文 -> 常驻运行循环（串行消费产帧/停止请求）。</summary>
    private void GlThreadEntry()
    {
        try
        {
            SetupGlOnThisThread();   // 在 GL 线程上建 EGL 上下文、纹理、SurfaceTexture、管线（上下文保持 current）
            _initialized = true;
            _initDone.Set();
            RunLoop();               // 常驻：串行化产帧，永不在帧间释放上下文
        }
        catch (Exception ex)
        {
            _initError = ex;
            // 线程即将死亡：复位 _initialized——否则后续 ConvertLatest 持续入队永不被消费的请求
            //（有 ConvertLatestTimeout 兜底不再挂死，但每请求白等 2s 拖垮解码节奏）。
            _initialized = false;
            // 异常路径补做上下文清理：原实现直接退出会泄漏 EGL 上下文/表面（display 引用计数不归还，
            // 反复异常逐次累积）。TeardownGlOnThisThread 幂等（字段守卫+逐项清零），二次进入安全。
            try
            {
                TeardownGlOnThisThread();
            }
            catch (Exception tex)
            {
                _logger?.LogWarning(tex, "[ANDROID-AHB] GL 线程异常路径清理失败（忽略，线程退出）。");
            }
            _initDone.Set();         // 解锁 Initialize（即使失败也要置位，避免死等）
            _logger?.LogWarning(ex, "[ANDROID-AHB] GL 线程初始化/运行异常，回退 CPU 路径。");
        }
    }

    /// <summary>
    /// 停止 GL 线程并释放桥接资源（幂等）。GL 对象在 GL 线程上销毁；等待有界（5 秒），
    /// 超时则跳过 Surface/SurfaceTexture 释放并记录警告，避免调用方被设备级停摆挂死。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 先通知 GL 线程停止并等其完成销毁（销毁在 GL 线程、上下文 current 下进行，确保 GL 对象正确释放）。
        if (_initialized && _glThread is { IsAlive: true })
        {
            _initialized = false; // 抢占：阻止任何新 ConvertLatest 入队（已在等待的请求由 GL 线程照常处理）
            _requestQueue.Enqueue(new FrameRequest { IsStop = true });
            _workSignal.Set();
            // 有界 Join：GL 线程若卡死在 ProduceFrame（gralloc 分配 / glFinish 设备级停摆），无界 Join
            // 会把 DisposeAsync 整体挂死（11 步无总超时）-> 重放永无响应。超时放行时跳过
            // Surface/SurfaceTexture 释放（可能与卡死线程的 updateTexImage 竞态，交终结器兜底）并大声记录。
            if (!_glThread.Join(TimeSpan.FromSeconds(5)))
            {
                _logger?.LogWarning("[ANDROID-AHB] GL 线程退出超时（疑似设备级停摆），跳过 Surface/SurfaceTexture 释放以解锁重放。");
                _glThread = null;
                return;
            }
        }
        _glThread = null;

        // Java 层 Surface/SurfaceTexture 不依赖 GL 上下文，停止后于任意线程释放即可。
        _surface?.Dispose();
        _surfaceTexture?.Dispose();
        _surface = null;
        _surfaceTexture = null;
    }

    // AHardwareBuffer 描述结构（与 NDK AHardwareBuffer_Desc 二进制兼容）
    [StructLayout(LayoutKind.Sequential)]
    private struct AHardwareBufferDesc
    {
        public uint Width;
        public uint Height;
        public uint Layers;
        public uint Format;
        public ulong Usage;
        public uint Stride;
        public uint Rfu0;
        public uint Rfu1;
    }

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
