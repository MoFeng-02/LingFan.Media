using System;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.Presenters.D3D11;

/// <summary>
/// D3D11 原生 GPU 视频呈现器。实现 <see cref="IGpuPresenter"/>，内部委托 <see cref="IVideoRenderer"/>
/// （D3D11Renderer）将视频帧直接合成到窗口 SwapChain。
/// </summary>
/// <remarks>
/// <para><b>无空域渲染</b>：本 Presenter 不含 Render——GPU 合成已由 <see cref="IVideoRenderer.Present"/>
/// 完成（SwapChain present 到窗口 HWND）。Avalonia 控件层（字幕、UI 叠加）位于窗口合成树之上。</para>
/// <para><b>HWND 来源</b>：<see cref="Initialize"/> 收到的 <see cref="IRenderTarget"/> 必须是 Pointer 类型
/// （携带窗口 HWND）。HWND 的解析（Visual -> TopLevel -> TryGetPlatformHandle）由 UI 层（如 Avalonia VideoView）
/// 在调用前完成，本类不依赖任何 UI 框架。</para>
/// <para><b>依赖倒置</b>：仅依赖 Abstractions 的 IVideoRenderer/IVideoRendererFactory 与 Presenters 的 IGpuPresenter；
/// 不引用 Avalonia 或具体 GPU 类型。D3D11Renderer 由 DI 注入的工厂创建。</para>
/// <para><b>线程安全</b>：Present（管线线程）与 Resize/Dispose/Initialize（UI 线程）通过 _rendererLock 互斥，
/// 防止 Detach 释放 SwapChain 与 Present 使用 SwapChain 原生竞态。<c>D3D11Renderer</c> 内部亦以
/// <c>_gate</c> 锁串行化所有原生方法，是跨调用方（Core 管线 + UI Presenter）的最终序列化点。</para>
/// <para><b>生命周期（实例级）</b>：<c>D3D11RendererFactory.Create</c> 每次返回新实例，归本 Presenter 所有，
/// 负责 Attach/Detach（管理 SwapChain 与 HWND 的绑定）并在 Dispose 时释放；工厂只共享 GPU 设备。
/// Attach 失败时释放半初始化实例后置空引用，由 UI 层捕获并降级到 SkiaVideoPresenter。</para>
/// <para><b>异步策略</b>：Initialize/Present/Clear/Resize 同步（native 分类，GPU 操作无 I/O 可 await）；
/// Dispose 同步快速释放（renderer.Dispose 为快速 COM 调用，非伪异步）。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射。</para>
/// </remarks>
public sealed class D3D11GpuPresenter : IGpuPresenter
{
    private readonly IVideoRendererFactory _rendererFactory;
    private readonly ILogger<D3D11GpuPresenter> _logger;
    private IVideoRenderer? _renderer;
    private IntPtr _hwnd;
    private int _width;
    private int _height;
    private float _scale;
    private bool _disposed;
    // 保护 _renderer 的并发访问：Present（管线线程）与 Resize/Dispose（UI 线程）互斥，
    // 防止 Detach 释放 SwapChain 与 Present 使用 SwapChain 原生竞态（D3D11Renderer 非线程安全）。
    private readonly object _rendererLock = new();

    /// <summary>
    /// 初始化 <see cref="D3D11GpuPresenter"/> 的新实例。
    /// </summary>
    /// <param name="rendererFactory">视频渲染器工厂（DI 注入 IVideoRendererFactory，通常由 AddD3D11Renderer 注册）。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    public D3D11GpuPresenter(IVideoRendererFactory rendererFactory, ILoggerFactory loggerFactory)
    {
        _rendererFactory = rendererFactory ?? throw new ArgumentNullException(nameof(rendererFactory));
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<D3D11GpuPresenter>();
    }

    /// <inheritdoc/>
    public void Initialize(IRenderTarget target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);

        // 中立层只接受 Pointer 渲染目标（HWND 已由 UI 层解析好）。
        // 不从 Visual 追溯 HWND——那会引入 UI 框架依赖，违背本项目的"与 UI 无关"设计。
        if (target.HandleType != RenderHandleType.Pointer || target.NativeHandle is not IntPtr hwnd)
            throw new NotSupportedException(
                $"D3D11 GPU Presenter 需要 Pointer 渲染目标（携带窗口 HWND），当前 HandleType={target.HandleType}。");

        _hwnd = hwnd;
        _width = target.Width;
        _height = target.Height;
        _scale = target.Scale;

        // 实例级模式：工厂每次 Create 返回新渲染器，归本 Presenter 所有。Attach 失败时释放
        // 半初始化实例后置空引用并向上抛出，由 UI 层（VideoView）捕获后降级到 SkiaVideoPresenter。
        var renderer = _rendererFactory.Create();
        try
        {
            renderer.Attach(CreatePointerTarget());
        }
        catch
        {
            renderer.Dispose();
            throw;
        }
        _renderer = renderer;
        _logger.LogDebug("D3D11 GPU Presenter 已附加（{Width}x{Height}）", _width, _height);
    }

    /// <inheritdoc/>
    public void Present(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(frame);
        if (_renderer is null)
        {
            // 渲染器未就绪：帧归还由管线 ReturnFrame 统一负责（只读借用契约）。
            // 多播通道下不得在此 Dispose，否则后续订阅方读到已释放帧（use-after-free）。
            return;
        }
        // 锁内双重检查：防止 Dispose（UI 线程）置 _disposed 后仍在进行的 Present 触达已释放的 SwapChain。
        lock (_rendererLock)
        {
            if (_disposed || _renderer is null)
            {
                // 同上：归还由管线负责，此处不得 Dispose。
                return;
            }
            _renderer.Present(frame);
        }
    }

    /// <inheritdoc/>
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_rendererLock)
        {
            _renderer?.Clear();
        }
    }

    /// <inheritdoc/>
    public void Resize(int width, int height, float scale)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_renderer is null) return;
        _width = width;
        _height = height;
        _scale = scale;
        // 锁内重建 SwapChain：与 Present 互斥，防止 Detach 释放 SwapChain 与 Present 使用 SwapChain 原生竞态。
        lock (_rendererLock)
        {
            if (_disposed || _renderer is null) return;
            // 重建 SwapChain（Detach 释放 Session 级资源，Attach 用新尺寸重建）
            _renderer.Detach();
            _renderer.Attach(CreatePointerTarget());
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // 与 Present/Resize 互斥，防止释放期间仍有 Present 访问 SwapChain。
        lock (_rendererLock)
        {
            if (_renderer is not null)
            {
                // 实例级模式：渲染器归本 Presenter 所有，Detach 释放本 HWND 的 SwapChain 后
                // Dispose 释放实例全部资源（共享设备仍由工厂持有）。
                _renderer.Detach();
                _renderer.Dispose();
                _renderer = null;
            }
        }
        _logger.LogDebug("D3D11 GPU Presenter 已释放");
    }

    private IRenderTarget CreatePointerTarget() => new GpuRenderTarget(_hwnd, _width, _height, _scale);
}
