using System;
using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;
using LingFan.Media.GPUShare.Android;
using LingFan.Media.Renderers.OpenGLES.Context;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.OpenGLES;

/// <summary>
/// OpenGL ES 视频渲染器（Android：libEGL + libGLESv2，ANativeWindow）。
/// </summary>
/// <remarks>
/// <para><b>跨平台边界（重要）</b>：本渲染器仅覆盖 <b>Android</b>（OpenGL ES 3.0，GLSL <c>#version 300 es</c>），
/// 作为低版本 Android 的<b>兜底上屏后端</b>——现代 Android 上屏由 Vulkan 后端覆盖。
/// 其余平台不属本渲染器范畴，分别由对应后端覆盖：
/// Windows->OpenGL 桌面渲染器 / Linux->Vulkan 或 OpenGL 桌面渲染器 / Apple->Metal 后端。</para>
/// <para><see cref="Attach"/> 对不支持的平台抛 <see cref="PlatformNotSupportedException"/> 并指明替代后端，fail-fast。</para>
/// <para><b>契约与线程模型</b>（镜像 D3D11/Vulkan/桌面 OpenGL）：</para>
/// <list type="bullet">
/// <item><see cref="InitializeAsync"/>：接口契约，无 I/O，返回 <see cref="Task.CompletedTask"/>。</item>
/// <item><see cref="Attach"/> / <see cref="Detach"/>：同步（native 分类），UI 线程，创建/释放 GLES 上下文。</item>
/// <item><see cref="Present"/> / <see cref="Clear"/>：同步（native 分类），渲染线程，GPU 操作。</item>
/// </list>
/// <para><b>线程安全</b>：<c>_gate</c> 锁串行化 Attach/Detach/Present/Clear/Dispose，化解管线线程 Present 与
/// UI 线程 Detach 的竞态（与 D3D11/桌面 OpenGL 同源）。</para>
/// <para><b>上下文生命周期</b>：GLES 上下文在 <see cref="Attach"/> 时建立（非工厂共享 Device 单例），工厂保持薄。
/// 当前无工厂级离屏 GLES 设备上下文（GPU 纹理零拷贝为未来增强），故工厂不注册 <see cref="IGpuDeviceContext"/>。</para>
/// <para><b>异步策略</b>：公开异步方法均为真异步签名但无 I/O 阻塞——<see cref="InitializeAsync"/> 返回
/// <see cref="Task.CompletedTask"/>、<see cref="DisposeAsync"/> 委托 <see cref="Dispose"/> + <see cref="ValueTask.CompletedTask"/>，
/// 二者皆非伪异步（无 <c>Task.Run</c> 包同步、无 await 硬阻塞）。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射；GLES 调用经 <see cref="GlesNative"/>（零反射 [LibraryImport]，libGLESv2 直接导出）。</para>
/// </remarks>
public sealed partial class OpenGLESRenderer : IVideoRenderer
{
    private readonly object _gate = new();
    private readonly ILogger? _logger;
    private IGlContext? _context;
    private GlesShaderPipeline? _shaderPipeline;
    private int _attachedWidth;
    private int _attachedHeight;
    private bool _attached;
    private bool _disposed;
    private int _presentSeq;
    private long _hardwareFrameCount;
    private AspectRatioMode _scaleMode = AspectRatioMode.Uniform;

    /// <summary>
    /// 渲染目标的重绘请求（能力自报的可选契约 <see cref="IRenderTargetRedrawRequest"/>）。
    /// </summary>
    /// <remarks>
    /// <para>写完一帧、交换缓冲之后调用一次，触发宿主下一拍上屏。
    /// Android 的 <c>TextureView</c> 不会因为缓冲被写入就自动重绘，缺这一步会表现为
    /// 像素回读正常、交换缓冲无错、画面却始终全黑。</para>
    /// <para>认不出该能力的目标（离屏、渲染器自管重绘循环）就跳过，不报错。</para>
    /// </remarks>
    private IRenderTargetRedrawRequest? _redrawRequest;

    // 有头 GPU vsync 呈现：1 个刷新周期（60Hz 约等于 16.67ms）
    private static readonly TimeSpan PresentationLatencyValue = TimeSpan.FromMilliseconds(16.67);

    /// <summary>初始化 <see cref="OpenGLESRenderer"/> 的新实例。</summary>
    /// <param name="logger">日志器（可为 null）。</param>
    public OpenGLESRenderer(ILogger? logger = null)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public TimeSpan PresentationLatency => PresentationLatencyValue;

    /// <summary>软帧宽高比缩放模式（契约层 <see cref="AspectRatioMode"/>）。默认 <see cref="AspectRatioMode.Uniform"/>（保持比例，留黑边）。</summary>
    public AspectRatioMode ScaleMode
    {
        get => _scaleMode;
        set => _scaleMode = value;
    }

    /// <inheritdoc />
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Attach(IRenderTarget target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);

        lock (_gate)
        {
            if (_disposed) return; // 锁外已检查，二次确认防御竞态

            if (_attached)
            {
                _logger?.LogWarning("OpenGLES 渲染器已附加渲染目标，先 Detach 再 Attach。");
                Detach();
            }

            if (target.HandleType != RenderHandleType.Pointer)
            {
                throw new NotSupportedException(
                    $"OpenGLES 渲染器仅支持 {nameof(RenderHandleType.Pointer)} 句柄类型，收到 {target.HandleType}。");
            }

            if (target.Width <= 0 || target.Height <= 0)
            {
                throw new ArgumentException(
                    $"渲染目标尺寸无效：{target.Width}x{target.Height}。", nameof(target));
            }

            // OpenGLES 渲染器仅覆盖 Android（OpenGL ES 3.0）。其余平台 fail-fast 指明替代后端。
            if (!OperatingSystem.IsAndroid())
            {
                throw new PlatformNotSupportedException(
                    "OpenGLES 渲染器仅支持 Android（OpenGL ES 3.0）。" +
                    "Windows 请使用 OpenGL 桌面渲染器；Linux 请使用 Vulkan 或 OpenGL 桌面渲染器；Apple 由 Metal 后端覆盖。");
            }

            try
            {
                if (target.NativeHandle is not IntPtr window || window == IntPtr.Zero)
                {
                    throw new ArgumentException(
                        "渲染目标的原生句柄无效——期望 IntPtr 类型的 ANativeWindow*。", nameof(target));
                }

                // Android 上屏窗口为 ANativeWindow*（opaque，经 IRenderTarget.NativeHandle 以 Pointer 传入的单一 IntPtr）。
                _context = new AndroidEglContext(window, _logger);

                // 重绘请求是可选能力，用类型判定（能力自报）：宿主不提供就跳过。
                _redrawRequest = target as IRenderTargetRedrawRequest;

                _attachedWidth = target.Width;
                _attachedHeight = target.Height;
                _shaderPipeline = new GlesShaderPipeline(_logger);
                _attached = true;

                _logger?.LogInformation(
                    "[OPENGLES-ATTACH] target={TW}x{TH} 上下文={Ctx} 版本={Major}.{Minor}",
                    target.Width, target.Height, "Android EGL",
                    _context.GlMajor, _context.GlMinor);
            }
            catch
            {
                _shaderPipeline?.Dispose();
                _shaderPipeline = null;
                _context?.Dispose();
                _context = null;
                throw;
            }
        }
    }

    /// <inheritdoc />
    public void Detach()
    {
        lock (_gate)
        {
            if (_disposed || !_attached) return;

            try
            {
                _context?.MakeCurrent();
                _shaderPipeline?.Dispose();
            }
            finally
            {
                _context?.ReleaseCurrent();
            }
            _shaderPipeline = null;
            _context?.Dispose();
            _context = null;
            _attachedWidth = 0;
            _attachedHeight = 0;
            _attached = false;
            _redrawRequest = null;
            _logger?.LogDebug("OpenGLES 渲染器已解绑渲染目标");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _context?.MakeCurrent();
                _shaderPipeline?.Dispose();
            }
            finally
            {
                _context?.ReleaseCurrent();
            }
            _shaderPipeline = null;
            _context?.Dispose();
            _context = null;
            _attachedWidth = 0;
            _attachedHeight = 0;
            _attached = false;
            _logger?.LogDebug("OpenGLES 渲染器已释放");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// 接口契约：GLES 资源释放为快速同步原生调用，无 I/O 可 await。
    /// 委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
