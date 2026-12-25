using System;
using System.Threading;
using System.Threading.Tasks;
using LingFan.Media.Abstractions;
using LingFan.Media.Apple.Shared;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.Renderers.Metal;

/// <summary>
/// Metal 视频渲染器（macOS / iOS / Mac Catalyst：CAMetalLayer + CoreAnimation，MTLDevice + 运行时编译 MSL）。
/// </summary>
/// <remarks>
/// <para><b>跨平台边界</b>：本渲染器仅覆盖 <b>Apple</b>（macOS / iOS / Mac Catalyst）。其余平台由各自后端覆盖：
/// Windows 用 D3D11；Linux 用 Vulkan 或 OpenGL 桌面；Android 用 OpenGL ES 或 Vulkan。</para>
/// <para><see cref="Attach"/> 对非 Apple 平台抛 <see cref="PlatformNotSupportedException"/> 并指明替代后端。
/// 句柄契约：<see cref="RenderHandleType.Surface"/>（宿主提供的 CAMetalLayer*，macOS/iOS/Mac Catalyst 均支持）或
/// <see cref="RenderHandleType.Pointer"/>（macOS NSView*，自动创建并挂载 CAMetalLayer）；iOS / Mac Catalyst 的 Pointer(UIView) 路径因
/// CGRect 结构传参的跨架构 ABI 风险，要求宿主以 Surface 传递 CAMetalLayer。</para>
/// <para><b>契约与线程模型</b>：</para>
/// <list type="bullet">
/// <item><see cref="InitializeAsync"/>：接口契约，无 I/O，返回 <see cref="Task.CompletedTask"/>。</item>
/// <item><see cref="Attach"/> / <see cref="Detach"/>：同步（native 分类），UI 线程，创建/释放 Metal 上下文。</item>
/// <item><see cref="Present"/> / <see cref="Clear"/>：同步（native 分类），渲染线程，GPU 操作。</item>
/// </list>
/// <para><b>线程安全</b>：<c>_gate</c> 锁串行化 Attach/Detach/Present/Clear/Dispose，避免管线线程 Present 与
/// UI 线程 Detach 竞态。Metal 命令队列线程安全，无 GLES 式上下文线程亲和，
/// 故 Present 无需 MakeCurrent/ReleaseCurrent，仅以 autorelease 池包裹每帧原生对象创建。</para>
/// <para><b>零拷贝消费</b>：Present 支持 <see cref="SoftwareFrameResource"/>（软帧上传）与
/// <see cref="IGpuTextureResource"/>（IOSurface 导入纹理直接 GPU 采样，经 MetalGpuFrameProducer 产出）。</para>
/// <para><b>上下文生命周期</b>：Metal 上下文在 <see cref="Attach"/> 时建立，工厂不持有 Device 单例。
/// 零拷贝生产者/设备上下文由 AddMetalRenderer 注册的 MetalGpuFrameProducer（Singleton）独立持有，
/// 与本渲染器的 Attach 上下文解耦（IOSurface 跨同机 Metal 设备可共享）。</para>
/// <para><b>异步策略</b>：公开异步方法均为真异步签名但无 I/O 阻塞——<see cref="InitializeAsync"/> 返回
/// <see cref="Task.CompletedTask"/>、<see cref="DisposeAsync"/> 委托 <see cref="Dispose"/> + <see cref="ValueTask.CompletedTask"/>，
/// 均无 <c>Task.Run</c> 包同步、无 await 硬阻塞。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射；Metal 调用经 <c>Apple.Shared</c> 互操作层（零反射 [LibraryImport]，objc_msgSend 多固定签名重载）。</para>
/// </remarks>
public sealed partial class MetalRenderer : IVideoRenderer
{
    private readonly object _gate = new();
    private readonly ILogger? _logger;
    private MetalContext? _context;
    private MetalShaderPipeline? _shaderPipeline;
    private int _attachedWidth;
    private int _attachedHeight;
    private bool _attached;
    private bool _disposed;
    private int _presentSeq;
    private AspectRatioMode _scaleMode = AspectRatioMode.Uniform;

    // 有头 GPU vsync 呈现：固定 1 个刷新周期，按 60Hz 取 16.67ms
    private static readonly TimeSpan PresentationLatencyValue = TimeSpan.FromMilliseconds(16.67);

    /// <summary>初始化 <see cref="MetalRenderer"/> 的新实例。</summary>
    /// <param name="logger">日志器（可为 null）。</param>
    public MetalRenderer(ILogger? logger = null)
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
    public void Present(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);

        lock (_gate)
        {
            if (_disposed) return;
            if (!_attached || _context is null || _shaderPipeline is null)
            {
                throw new InvalidOperationException("渲染器未附加渲染目标，无法 Present。");
            }

            // 每帧原生对象（可绘制层、纹理描述符、命令缓冲等）置于 autorelease 池内，避免 NativeAOT 无池环境下的逐帧泄漏。
            nint pool = AppleRuntime.objc_autoreleasePoolPush();
            try
            {
                switch (frame.Resource)
                {
                    case ISoftwareFrameResource sw:
                    {
                        var (drawable, texture, w, h) = _context.NextDrawable();
                        _shaderPipeline.Present(sw, w, h, _scaleMode, drawable, texture);
                        break;
                    }

                    case IGpuTextureResource gpu:
                    {
                        // 零拷贝路径：IOSurface 导入纹理直接 GPU 采样（无像素拷贝）。
                        var (drawable, texture, w, h) = _context.NextDrawable();
                        _shaderPipeline.PresentGpu(gpu, w, h, _scaleMode, drawable, texture);
                        break;
                    }

                    default:
                        throw new NotSupportedException(
                            $"不支持的帧资源类型：{frame.Resource?.GetType().Name ?? "null"}。" +
                            "Metal 渲染器支持 SoftwareFrameResource 与 IGpuTextureResource（IOSurface 导入）。");
                }

                _presentSeq++;
            }
            finally
            {
                AppleRuntime.objc_autoreleasePoolPop(pool);
            }
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_disposed || !_attached || _context is null) return;

            nint pool = AppleRuntime.objc_autoreleasePoolPush();
            try
            {
                // 呈现一帧纯黑（clear 语义：清空当前画面）。Metal 渲染目标以 drawable 纹理呈现。
                var (drawable, texture, w, h) = _context.NextDrawable();
                ClearToBlack(texture, w, h, drawable);
            }
            finally
            {
                AppleRuntime.objc_autoreleasePoolPop(pool);
            }
        }
    }

    private void ClearToBlack(nint targetTexture, int w, int h, nint drawable)
    {
        nint rpDesc = AppleRuntime.objc_msgSend(AppleRuntime.Class("MTLRenderPassDescriptor"), AppleRuntime.Sel("renderPassDescriptor"));
        nint caArr = AppleRuntime.objc_msgSend(rpDesc, AppleRuntime.Sel("colorAttachments"));
        nint ca0 = AppleRuntime.objc_msgSend(caArr, AppleRuntime.Sel("objectAtIndexedSubscript:"), (nuint)0);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setTexture:"), targetTexture);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setLoadAction:"), MetalConstants.LoadActionClear);
        AppleRuntime.MTLClearColor cc = new() { Red = 0, Green = 0, Blue = 0, Alpha = 1 };
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setClearColor:"), cc);
        AppleRuntime.objc_msgSend(ca0, AppleRuntime.Sel("setStoreAction:"), MetalConstants.StoreActionStore);

        nint cb = AppleRuntime.objc_msgSend(_context!.Queue, AppleRuntime.Sel("commandBuffer"));
        nint enc = AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("renderCommandEncoderWithDescriptor:"), rpDesc);
        AppleRuntime.objc_msgSend(enc, AppleRuntime.Sel("endEncoding"));
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("presentDrawable:"), drawable);
        AppleRuntime.objc_msgSend(cb, AppleRuntime.Sel("commit"));
        // commandBuffer 返回 autoreleased 对象（由调用方 autorelease 池回收）；不在此处 release。
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            _shaderPipeline?.Dispose();
            _shaderPipeline = null;
            _context?.Dispose();
            _context = null;
            _attachedWidth = 0;
            _attachedHeight = 0;
            _attached = false;
            _logger?.LogDebug("Metal 渲染器已释放");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// 接口契约：Metal 资源释放为快速同步原生调用，无 I/O 可 await。
    /// 委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
