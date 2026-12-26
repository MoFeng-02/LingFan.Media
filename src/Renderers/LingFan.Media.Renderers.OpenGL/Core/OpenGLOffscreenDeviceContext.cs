using System.Runtime.InteropServices;
using LingFan.Media.Abstractions;
using LingFan.Media.Renderers.OpenGL.Context;
using LingFan.Media.Renderers.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGL;

/// <summary>
/// OpenGL 工厂级离屏 GL 设备上下文（实现 <see cref="IGpuDeviceContext"/> 中立桥）。
/// </summary>
/// <remarks>
/// <para><b>设计目标</b>：与 D3D11/Vulkan 的工厂级共享设备对称——解码后端在 decode-init 阶段
/// 即可经 <see cref="IGpuDeviceContext"/> 拿到设备句柄启用硬解 + 零拷贝。</para>
/// <para>本类型在工厂级以<b>离屏 GL 上下文</b>建立共享组所有者：Windows 用 1x1 隐藏窗口 + WGL 3.3 core
/// （<see cref="WglContext.CreateOffscreen"/>）；Linux 用 EGL 默认显示 + pbuffer 表面 + 桌面 GL 3.3
/// （<see cref="EglContext.CreateOffscreen"/>）。其上下文句柄作为 <see cref="IGpuDeviceContext.DeviceHandle"/> 与
/// 共享组句柄暴露，渲染器 on-screen 上下文以 <see cref="ShareHandle"/> 接入同一共享组，使解码侧产出的 GL 纹理
/// 对渲染器可见——零拷贝链路与 D3D11/Vulkan 完全同源。</para>
/// <para><b>跨平台</b>：仅 Windows(WGL) / Linux(EGL) 两条桌面 GL 路径（Apple 由 Metal 覆盖、Android 由 Vulkan 覆盖）。
/// 函数指针为进程级静态（<see cref="GLNative.LoadModern"/> 幂等），多上下文复用，无重复解析。</para>
/// <para><b>异步策略</b>：<see cref="IGpuDeviceContext.InitializeAsync"/> 为接口契约——离屏上下文由工厂延迟创建并注入，
/// 无真实 I/O await，返回 <see cref="Task.CompletedTask"/>（非伪异步）。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射；GL/Win32/EGL 绑定经 <see cref="GLNative"/>（零反射 [LibraryImport]）。</para>
/// </remarks>
public sealed unsafe class OpenGLOffscreenDeviceContext : IGpuDeviceContext, IDisposable
{
    private readonly SharedResourceLifetime _lifetime;
    private readonly ILogger? _logger;
    private readonly object _lock = new();
    // GL 访问串行锁：共享组所有者 HGLRC 可能被多线程并发 MakeCurrent（解码线程 import / 渲染线程 dispose），
    // 而一个 HGLRC 同时只能 current 于一条线程，并发会令另一线程的 WGL 函数指针失效 -> AV。
    // 所有经本上下文的 MakeCurrent/GL 操作须在此锁内串行（生产者 import 与帧资源 dispose 共用同一实例锁）。
    private readonly object _glAccessLock = new();
    private IGlContext? _offscreen;
    private GpuDeviceCapabilities _capabilities = new("Unknown", 0, 0, 16384, false, false, -1);
    private int _disposeRequested;

    /// <summary>初始化 <see cref="OpenGLOffscreenDeviceContext"/> 的新实例。</summary>
    public OpenGLOffscreenDeviceContext(ILogger? logger = null)
    {
        _logger = logger;
        _lifetime = new SharedResourceLifetime(ReleaseContext);
    }

    internal SharedResourceLifetime Lifetime => _lifetime;

    /// <inheritdoc/>
    GPUApiType IGpuDeviceContext.ApiType => GPUApiType.OpenGL;

    /// <inheritdoc/>
    nint IGpuDeviceContext.DeviceHandle => _offscreen?.ContextHandle ?? nint.Zero;

    /// <inheritdoc/>
    nint IGpuDeviceContext.ContextHandle => _offscreen?.PlatformDisplay ?? nint.Zero;

    /// <inheritdoc/>
    bool IGpuDeviceContext.IsInitialized => _offscreen is not null;

    /// <summary>共享组所有者上下文句柄（HGLRC / EGLContext）。渲染器 on-screen 上下文以此作为 shareContext 接入。</summary>
    public nint ShareHandle => _offscreen?.ContextHandle ?? nint.Zero;

    /// <summary>离屏上下文的平台显示句柄（HDC / EGLDisplay）。共享组所有者所在显示——上屏上下文须在其上创建，共享组才有效（EGL 要求同一 EGLDisplay）。</summary>
    public nint OffscreenDisplay => _offscreen?.PlatformDisplay ?? nint.Zero;

    /// <summary>GL 访问串行锁。生产者（解码线程 import）与帧资源（渲染线程 dispose）对共享组所有者 HGLRC 的
    /// MakeCurrent/GL 操作须在此锁内串行，避免同一 HGLRC 并发 current 于两线程导致 WGL 函数指针失效（AV）。</summary>
    public object GlAccessLock => _glAccessLock;

    /// <summary>将离屏上下文绑定到调用线程（供零拷贝导入等需要共享组上下文的 GL 操作）。</summary>
    public void MakeCurrent() => _offscreen?.MakeCurrent();

    /// <summary>解绑调用线程上的离屏上下文。</summary>
    public void ReleaseCurrent() => _offscreen?.ReleaseCurrent();

    /// <summary>确保离屏 GL 设备上下文已建立（线程安全，幂等）。首次访问时按平台创建。</summary>
    public void EnsureCreated()
    {
        if (_offscreen is not null) return;
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);
        lock (_lock)
        {
            if (_offscreen is not null) return;
            ObjectDisposedException.ThrowIf(_disposeRequested != 0, this);

            IGlContext ctx = OperatingSystem.IsWindows()
                ? WglContext.CreateOffscreen(_logger)
                : OperatingSystem.IsLinux()
                    ? EglContext.CreateOffscreen(_logger)
                    : throw new PlatformNotSupportedException(
                        "OpenGL 设备上下文仅支持 Windows(WGL) / Linux(EGL)，当前平台不可用。");

            _offscreen = ctx;
            _capabilities = QueryCapabilities();
            _logger?.LogInformation(
                "[OPENGL-DEVICE] 离屏 GL 设备上下文已建立（{Api}，共享组所有者）renderer={Renderer} maxTex={MaxTex}px",
                OperatingSystem.IsWindows() ? "WGL" : "EGL", _capabilities.DeviceName, _capabilities.MaxTextureSize);
        }
    }

    private GpuDeviceCapabilities QueryCapabilities()
    {
        if (_offscreen is null)
            return new GpuDeviceCapabilities("Unknown", 0, 0, 16384, false, false, -1);

        _offscreen.MakeCurrent();
        try
        {
            int maxTex = 16384;
            GLNative.glGetIntegerv(GLNative.GlMaxTextureSize, &maxTex);

            string name = "Unknown";
            nint pName = GLNative.glGetString(GLNative.GlRenderer);
            if (pName != nint.Zero)
                name = Marshal.PtrToStringAnsi(pName) ?? "Unknown";

            // 原始版本串：GlVersionQuery 解析失败时 GlMajor/GlMinor 保持默认 3.3（假象），原始串是唯一真值。
            nint pVersion = GLNative.glGetString(GLNative.GlVersionConst);
            string version = pVersion != nint.Zero ? Marshal.PtrToStringAnsi(pVersion) ?? "Unknown" : "Unknown";
            _logger?.LogInformation("[OPENGL-DEVICE] 离屏 GL 版本串：{Version}", version);

            // GL 3.3 core 无计算着色器（GL 4.3+）；硬解支持属未来 interop 范围，此处保守填 false。
            return new GpuDeviceCapabilities(name, 0, 0, maxTex, false, false, -1);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "OpenGL 设备能力查询失败，使用默认快照。");
            return new GpuDeviceCapabilities("Unknown", 0, 0, 16384, false, false, -1);
        }
        finally
        {
            _offscreen.ReleaseCurrent();
        }
    }

    /// <inheritdoc/>
    Task IGpuDeviceContext.InitializeAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureCreated();
        return Task.CompletedTask; // 离屏上下文由工厂创建并注入，无 I/O
    }

    /// <inheritdoc/>
    GpuDeviceCapabilities IGpuDeviceContext.GetCapabilities() => _capabilities;

    /// <inheritdoc/>
    object? IGpuDeviceContext.SharedDevice => null;

    /// <inheritdoc/>
    object? IGpuDeviceContext.SharedPhysicalDevice => null;

    /// <inheritdoc/>
    uint IGpuDeviceContext.VideoQueueFamilyIndex => uint.MaxValue;

    /// <inheritdoc/>
    uint IGpuDeviceContext.GraphicsQueueFamilyIndex => uint.MaxValue;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) == 0)
            _lifetime.Release();
    }

    private void ReleaseContext()
    {
        // 由 SharedResourceLifetime.Release 在 SyncRoot 内且仅调用一次；此处不再重入加锁。
        _offscreen?.Dispose();
        _offscreen = null;
    }
}
