using System.Buffers;
using LingFan.Media.Renderers.D3D11.DirectComposition;
using LingFan.Media.Renderers.D3D11.Shaders;

namespace LingFan.Media.Renderers.D3D11;

/// <summary>
/// Direct3D 11 视频渲染器。将 <see cref="VideoFrame"/> 呈现到 SwapChain。
/// </summary>
/// <remarks>
/// <para><b>异步策略</b>：</para>
/// <list type="bullet">
/// <item><see cref="InitializeAsync"/>：接口契约，返回 <see cref="Task.CompletedTask"/>
/// （D3D11 设备由 <see cref="D3D11RendererFactory"/> 创建，无 I/O）。</item>
/// <item><see cref="Attach"/>/<see cref="Detach"/>：同步（native 分类），UI 线程，创建/释放 SwapChain。</item>
/// <item><see cref="Present"/>/<see cref="Clear"/>：同步（native 分类），渲染线程，GPU 操作。</item>
/// <item><see cref="Dispose"/>：同步快速释放（sync 分类）。</item>
/// <item><see cref="DisposeAsync"/>：接口契约，委托 <see cref="Dispose"/> + <see cref="ValueTask.CompletedTask"/>。
/// D3D11 GPU 释放为快速同步 COM 调用，无 I/O 可 await，非伪异步。</item>
/// </list>
/// <para><b>线程安全（_gate 锁串行化）</b>：内部 <c>_gate</c> 锁串行化 Attach/Detach/Present/Clear/Dispose，
/// 可安全应对<b>管线线程 Present</b> 与 <b>UI 线程 Resize/Detach</b> 的并发竞态
/// （D3D11GpuPresenter 的 <c>_rendererLock</c> 与 Core VideoPipeline 的 Present 均汇聚到本锁）。
/// 单例渲染器被 UI 与 Core 管线共享时，本锁是唯一的跨调用方序列化点。</para>
/// <para><b>AOT 兼容</b>：sealed 类，无反射，pattern matching 匹配 IFrameResource 类型。</para>
/// <para><b>资源所有权</b>：ID3D11Device/ID3D11DeviceContext 由工厂持有（共享 Singleton，本类不 Dispose），
/// SwapChain/BackBuffer/RenderTargetView/StagingTexture 由本类持有（Session 级，Detach/Dispose 释放）。</para>
/// <para>软件帧支持 GPU Shader 缩放（帧尺寸 不等于 目标尺寸）与
/// YUV 像素格式（YUV420P/YUV422P/YUV444P/NV12/NV21，PS 内 BT.601 全范围转换）——
/// 经 <see cref="D3D11ShaderPipeline"/>。BGRA32/RGBA32 且尺寸一致仍走 CopyResource 快路径。
/// NV12/P010 GPU 纹理经显存内复制和分平面 SRV 呈现，BGRA/RGBA 尺寸一致时仍走 CopyResource 快路径。</para>
/// </remarks>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal sealed partial class D3D11Renderer : IVideoRenderer
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly ILogger<D3D11Renderer> _logger;

    private IDXGISwapChain? _swapChain;
    private ID3D11Texture2D? _backBuffer;
    private ID3D11RenderTargetView? _renderTargetView;
    private ID3D11Texture2D? _stagingTexture;
    private ID3D11Query? _gpuFrameDoneQuery;
    private uint _stagingWidth;
    private uint _stagingHeight;

    /// <summary>Shader 管线（懒创建；设备级资源，随渲染器 Dispose 释放，不随 Detach 释放）。</summary>
    private D3D11ShaderPipeline? _shaderPipeline;

    /// <summary>DirectComposition 互操作（无空域渲染，null=回退到 HWND SwapChain）。</summary>
    private D3D11CompositionInterop? _dcomp;

    private bool _disposed;
    private bool _attached;

    /// <summary>诊断：剩余待回读落盘的 backbuffer 帧数（由 <c>LINGFAN_D3D11_DUMP</c> 门控，0=关闭）。</summary>
    private int _dumpRemaining = D3D11Diagnostics.DumpCount;

    /// <summary>诊断：已落盘的 backbuffer 序号。</summary>
    private int _dumpIndex;

    /// <summary>诊断：Present 序号（从 1 起），用于 DUMP_SKIP/DUMP_EVERY 采样控制。</summary>
    private long _presentSeq;

    /// <summary>软帧/硬解帧宽高比缩放模式（契约层 <see cref="AspectRatioMode"/>）。默认 <see cref="AspectRatioMode.Uniform"/>（信箱）。</summary>
    private AspectRatioMode _scaleMode = AspectRatioMode.Uniform;

    /// <summary>诊断：源->目标缩放比只在首帧记一次（避免每帧刷屏）。</summary>
    private bool _loggedScaleOnce;

    /// <summary>
    /// 音画同步的呈现提前量：<c>Present->上屏</c> 端到端延迟的估计值，按 60Hz 显示器标定，常量 40ms。
    /// 视频帧在音频时钟到达 PTS 前 40ms 调用 Present，像素恰在 PTS 时经 vsync 扫描出。
    /// </summary>
    /// <remarks>
    /// <para>该值不是显示器刷新周期：只把 16.67ms 刷新周期当阈值时视频恒定偏晚（delta 为负）。
    /// D3D11 的 vsync 锁定 swapchain 端到端延迟 = 最坏 vsync 相位（16.67ms）+ Present()/消费者管线路径延迟，
    /// 故取 40ms，使 delta 收敛到约 0。</para>
    /// <para>本值不随 <c>Attach</c> 重算（按实际刷新率取值需枚举输出显示器）：非 60Hz 显示器用
    /// <c>LINGFAN_SYNC_LEAD_MS</c> 在 VideoPipeline 侧叠加微调。</para>
    /// </remarks>
    private TimeSpan _presentationLatency = TimeSpan.FromMilliseconds(40.0);

    /// <summary>
    /// 串行化所有原生方法（Attach/Detach/Present/Clear/Dispose），化解管线线程 Present 与
    /// UI 线程 Resize/Detach 的并发原生竞态（_gate 锁）。普通 <see langword="lock"/>，同线程可重入。
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// 初始化 <see cref="D3D11Renderer"/> 的新实例。
    /// </summary>
    /// <param name="device">共享 D3D11 设备（不由本类释放）。</param>
    /// <param name="context">共享 D3D11 设备上下文（不由本类释放）。</param>
    /// <param name="logger">日志器。</param>
    internal D3D11Renderer(ID3D11Device device, ID3D11DeviceContext context, ILogger<D3D11Renderer> logger)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// 是否已释放。供工厂判断缓存单例是否需要重建（缓存单例安全复用）。
    /// </summary>
    internal bool IsDisposed => _disposed;

    /// <inheritdoc />
    /// <remarks>真实「Present->上屏」延迟 = 端到端呈现延迟（最坏 vsync 相位 + Present()/消费者管线路径），固定取 40ms。</remarks>
    public TimeSpan PresentationLatency => _presentationLatency;

    /// <summary>软帧/硬解帧宽高比缩放模式（契约层 <see cref="AspectRatioMode"/>）。默认 <see cref="AspectRatioMode.Uniform"/>（保持比例，留黑边）。</summary>
    public AspectRatioMode ScaleMode
    {
        get => _scaleMode;
        set => _scaleMode = value;
    }

    /// <inheritdoc/>
    /// <remarks>接口契约：设备由工厂创建，无 I/O，返回 <see cref="Task.CompletedTask"/>。</remarks>
    public Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_gate)
        {
            if (_disposed || !_attached || _renderTargetView is null || _swapChain is null) return;

            // 清除为透明黑色
            _context.ClearRenderTargetView(_renderTargetView, new Color4(0, 0, 0, 0));

            // 呈现清除后的画面（SyncInterval=0 立即显示，不等 VSync）
            // 同 Present——设备丢失须以类型化异常上抛
            var clearResult = _swapChain.Present(0u, PresentFlags.None);
            ThrowIfDeviceLost(clearResult, "Clear/Present");
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            // 直接释放资源，不依赖 Detach()（Detach 检查 _attached，
            // 若 Attach 中途失败 _attached=false 会导致泄漏）
            ReleaseSessionResources();
            _shaderPipeline?.Dispose(); // 设备级 Shader 资源随渲染器释放
            _shaderPipeline = null;
            _attached = false;
            _logger.LogDebug("D3D11 渲染器已释放");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 接口契约：D3D11 GPU 释放为快速同步 COM 调用，无 I/O 可 await。
    /// 委托 <see cref="Dispose"/> + 返回 <see cref="ValueTask.CompletedTask"/>，非伪异步。
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    // 内部方法（均由加锁的公开方法调用，自身不再加锁）

    /// <summary>
    /// 释放 Session 级资源（SwapChain / BackBuffer / RenderTargetView / StagingTexture）。
    /// 不释放共享设备/上下文（由工厂管理）。
    /// </summary>
    private void ReleaseSessionResources()
    {
        _gpuFrameDoneQuery?.Dispose();
        _gpuFrameDoneQuery = null;
        // 先释放 DirectComposition（断开 SwapChain 与窗口的合成关联）
        _dcomp?.Dispose();
        _dcomp = null;

        _stagingTexture?.Dispose();
        _stagingTexture = null;
        _stagingWidth = 0;
        _stagingHeight = 0;

        _renderTargetView?.Dispose();
        _renderTargetView = null;

        _backBuffer?.Dispose();
        _backBuffer = null;

        _swapChain?.Dispose();
        _swapChain = null;
    }
}

