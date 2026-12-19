using AwAUI.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// AwAUI 视频视图：把 <see cref="GpuViewport"/> 与 DI 中的 AwAUI 视频渲染器接在一起。
/// </summary>
/// <remarks>
/// <para><b>职责</b>：从已注册的 <see cref="IVideoRendererFactory"/> 中按「后注册优先」解析一个
/// <see cref="IAwAuiVideoRenderer"/>，把它绑定为渲染目标，再把内部 <see cref="GpuViewport"/> 的
/// 就绪、逐帧节拍与上下文丢失回调转交给渲染器；绑定 <see cref="Player"/> 后订阅
/// <see cref="IMediaPlayer.VideoFrameAvailable"/>，在管线线程把帧交给渲染器。</para>
/// <para><b>为什么「后注册优先」</b>：<c>AddAwAuiVideoRenderer()</c> 注册的工厂要让播放器与视图都选中本宿主通道，
/// 与 Microsoft DI 解析单一服务时「最后注册者胜出」的语义一致；其它平台渲染器工厂（如需要窗口句柄的 D3D11 SwapChain）
/// 在 AwAUI 视口内没有可附加的原生目标，由控件跳过。</para>
/// <para><b>线程模型</b>：<see cref="Player"/> 与 <see cref="AfterRenderTick"/> 在 UI 线程使用；
/// 帧投递由播放管线线程调用，只转交渲染器，不触碰任何 AwAUI 元素。</para>
/// <para><b>生命周期</b>：构造时解析并附加渲染器；控件卸载时退订播放器并释放渲染器。
/// 同一组件实例再次挂载时会重新从 DI 解析渲染器并触发一次重建，让新的 <see cref="GpuSurface"/> 绑定到视口。</para>
/// <para><b>AOT 兼容</b>：无反射、无动态代码。</para>
/// </remarks>
public sealed partial class VideoView : Component, IRenderTarget
{
    private readonly IServiceProvider _services;
    private readonly ILogger<VideoView> _logger;
    private readonly string? _viewportClass;
    private readonly object _gate = new();
    private readonly State<int> _revision = new(0);
    private readonly Action<GpuViewportReadyEventArgs> _interopReadyCallback;
    private readonly Action<GpuViewportFrameEventArgs> _renderTickCallback;
    private readonly Action _contextLostCallback;

    private IAwAuiVideoRenderer? _renderer;
    private IMediaPlayer? _player;
    private GpuViewportElement? _viewportElement;
    private long _lastBitmapSurfaceSerial = -1;
    private bool _subscribed;
    private bool _mounted;

    /// <summary>
    /// 初始化 <see cref="VideoView"/> 的新实例。
    /// </summary>
    /// <param name="services">应用服务容器，须已包含由 <c>AddAwAuiVideoRenderer()</c> 注册的渲染器工厂。</param>
    /// <param name="viewportClass">可选：赋给内部 <see cref="GpuViewport"/> 的 CSS 类名。</param>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> 为 null。</exception>
    public VideoView(IServiceProvider services, string? viewportClass = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _viewportClass = viewportClass;
        _logger = services.GetService<ILogger<VideoView>>() ?? NullLogger<VideoView>.Instance;
        _interopReadyCallback = OnInteropReady;
        _renderTickCallback = OnRenderTick;
        _contextLostCallback = OnContextLost;
        EnsureRenderer();
    }

    /// <summary>已绑定的播放器；设置后在 UI 线程接上或断开视频帧事件。</summary>
    /// <remarks>消费方应先 <c>await player.OpenAsync()</c> 完成，再赋本属性。</remarks>
    public IMediaPlayer? Player
    {
        get
        {
            lock (_gate)
                return _player;
        }
        set
        {
            lock (_gate)
            {
                if (ReferenceEquals(_player, value))
                    return;

                UnsubscribeLocked();
                _player = value;
                SubscribeLocked();
            }
        }
    }

    /// <summary>当前附加的渲染器；解析失败时为 null。</summary>
    public IAwAuiVideoRenderer? Renderer => Volatile.Read(ref _renderer);

    /// <summary>当前渲染器的运行计数；渲染器不支持统计或尚未就绪时为 null。</summary>
    public IAwAuiVideoStats? Stats => Volatile.Read(ref _renderer) as IAwAuiVideoStats;

    /// <summary>AwAUI 每完成一次视口渲染节拍后触发（UI 线程），供页面刷新状态文本。</summary>
    public event Action? AfterRenderTick;

    /// <summary>等待当前渲染器报告 GPU 互操作状态；没有渲染器时立即返回 <see langword="false"/>。</summary>
    /// <param name="timeout">等待上限。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>GPU 互操作可用返回 <see langword="true"/>。</returns>
    public Task<bool> WaitForInteropAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        IAwAuiVideoRenderer? renderer = Volatile.Read(ref _renderer);
        return renderer is null
            ? Task.FromResult(false)
            : renderer.WaitForInteropAsync(timeout, ct);
    }

    /// <inheritdoc/>
    protected override Node Build()
    {
        _ = _revision.Value;
        IAwAuiVideoRenderer? renderer = Volatile.Read(ref _renderer);
        return new GpuViewport
        {
            Surface = renderer?.Surface,
            ContinuousRendering = renderer is not null,
            OnInteropReady = renderer is null ? null : _interopReadyCallback,
            OnRenderTick = renderer is null ? null : _renderTickCallback,
            OnContextLost = renderer is null ? null : _contextLostCallback,
            Class = _viewportClass,
        };
    }

    /// <inheritdoc/>
    protected override void OnMount()
    {
        base.OnMount();
        lock (_gate)
            _mounted = true;

        // 组件实例卸载后再次挂载：Build 阶段渲染器为空，重新解析后请求一次重建以绑定新的 Surface。
        if (Volatile.Read(ref _renderer) is null && EnsureRenderer())
            _revision.Value = _revision.Peek() + 1;

        UpdateSubscription();
    }

    /// <inheritdoc/>
    protected override void OnUnmount()
    {
        base.OnUnmount();
        IAwAuiVideoRenderer? renderer;
        lock (_gate)
        {
            _mounted = false;
            UnsubscribeLocked();
            renderer = _renderer;
            _renderer = null;
        }

        _viewportElement = null;
        ReleaseRenderer(renderer);
    }

    private void OnInteropReady(GpuViewportReadyEventArgs args)
    {
        _viewportElement = args.Element;
        Volatile.Read(ref _renderer)?.OnInteropReady(args);
    }

    private void OnRenderTick(GpuViewportFrameEventArgs args)
    {
        Volatile.Read(ref _renderer)?.OnRenderTick(args);

        // AwAUI 的局部光栅化在同一管线帧还有其它 UI 变更时采用管线损伤，不合并仅由外部 surface
        // 标记的损伤；CPU 位图帧在此把视口自身标脏，保证视频区域进入本帧损伤矩形。
        // GPU 纹理帧继续走 AwAUI 的 GpuSurfacePresentDirty 零重录路径。
        GpuSurfaceFrame? frame = args.Surface.AcquireLatestFrame();
        if (frame is { Texture: null, SoftwareFallback: not null }
            && args.Surface.FrameSerial != _lastBitmapSurfaceSerial)
        {
            _lastBitmapSurfaceSerial = args.Surface.FrameSerial;
            _viewportElement?.RequestRender();
        }

        AfterRenderTick?.Invoke();
    }

    private void OnContextLost()
    {
        Volatile.Read(ref _renderer)?.OnContextLost();
    }

    RenderTargetType IRenderTarget.Type => RenderTargetType.Custom;

    RenderHandleType IRenderTarget.HandleType => RenderHandleType.None;

    object IRenderTarget.NativeHandle => this;

    // 布局与视口像素尺寸由内部 GpuViewport 管理；渲染器不依赖这两个值。
    int IRenderTarget.Width => 0;

    int IRenderTarget.Height => 0;

    float IRenderTarget.Scale => 1f;
}
