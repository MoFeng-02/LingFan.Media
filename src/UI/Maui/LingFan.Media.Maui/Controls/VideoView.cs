using LingFan.Media.Abstractions;

namespace LingFan.Media.Maui;

// VideoView 的属性与生命周期职责段（部分类，按职责拆分，编译期等价）。
// 渲染器回退链在 RendererChain 段；播放器绑定与帧投递在 PlayerBinding 段。
/// <summary>
/// MAUI 平台的视频显示控件：把 <see cref="IMediaPlayer"/> 的视频帧渲染到控件自己的绘制面上，
/// 不创建子窗口、不挖孔（无空域）。
/// </summary>
/// <remarks>
/// <para><b>与 Avalonia 层的关系</b>：职责与 <c>LingFan.Media.Avalonia.VideoView</c> 同构——
/// 解析 DI 中的 <see cref="IVideoRendererFactory"/> 集合、按注册顺序异常驱动回退、
/// 订阅 <see cref="IMediaPlayer.VideoFrameAvailable"/> 把帧交给渲染器。
/// 差别只在「平台画布从哪来」：Avalonia 是 <c>DrawingContext</c>，
/// MAUI/Windows 是 Win2D <c>CanvasControl</c>（经 <see cref="IMauiRenderSurface"/> 抽象）。</para>
/// <para><b>为什么本类同时实现 <see cref="IMauiRenderSurface"/></b>：渲染器的 <c>Attach</c> 只拿得到
/// <see cref="IRenderTarget"/>，让它再去 cast 具体控件就等于把控件类型写进渲染器（违反规则六·第 3 条）。
/// 控件自己实现宿主表面契约后，渲染器只需判 <c>target is IMauiRenderSurface</c>，与平台无关。</para>
/// <para><b>无空域的实现原理（Windows）</b>：平台视图是 Win2D <c>CanvasControl</c>，
/// 它的渲染目标是 <c>SurfaceImageSource</c>——由 XAML 合成器直接合成的位图表面，
/// 不是子 HWND/SwapChainPanel，因此不存在「视频区域被独立表面覆盖、其它 XAML 内容无法叠加」的空域问题。
/// 视频帧经 <c>ID2D1DeviceContext::CreateBitmapFromDxgiSurface</c> 包成 <c>CanvasBitmap</c>（零拷贝），
/// 再由 <c>DrawingSession.DrawImage</c> 在 GPU 内合成到该表面。</para>
/// <para><b>线程模型</b>：<see cref="Player"/> 等 BindableProperty 只能在 UI 线程改；
/// <see cref="PresentFrame"/> 由管线线程调用，内部不碰任何 UI 对象，只把帧交给渲染器。</para>
/// <para><b>AOT 兼容</b>：sealed、无反射、无动态类型。</para>
/// </remarks>
public sealed partial class VideoView : View, IRenderTarget, IMauiRenderSurface
{
    /// <summary>已绑定的播放器。</summary>
    /// <remarks>
    /// <b>调用方契约</b>：应先 <c>await player.OpenAsync()</c> 完成（Session 就绪）再赋本属性；
    /// 属性回调不可异步（<b>async void 绝对禁止</b>），无法在此 await 打开过程。
    /// </remarks>
    public static readonly BindableProperty PlayerProperty = BindableProperty.Create(
        nameof(Player),
        typeof(IMediaPlayer),
        typeof(VideoView),
        defaultValue: null,
        propertyChanged: (b, o, n) => ((VideoView)b).OnPlayerChanged((IMediaPlayer?)o, (IMediaPlayer?)n));

    /// <summary>渲染器偏好（按工厂类型名匹配，置顶尝试）。null = 完全按 DI 注册顺序。</summary>
    public static readonly BindableProperty RendererTypeProperty = BindableProperty.Create(
        nameof(RendererType),
        typeof(Type),
        typeof(VideoView),
        defaultValue: null,
        propertyChanged: (b, _, _) => ((VideoView)b).OnRendererTypeChanged());

    /// <summary>画面适配方式。</summary>
    public static readonly BindableProperty AspectRatioModeProperty = BindableProperty.Create(
        nameof(AspectRatioMode),
        typeof(AspectRatioMode),
        typeof(VideoView),
        defaultValue: AspectRatioMode.Uniform,
        propertyChanged: (b, _, n) => ((VideoView)b).OnAspectRatioChanged((AspectRatioMode)n));

    /// <summary>是否正在加载（打开 / 缓冲中）。</summary>
    public static readonly BindableProperty IsLoadingProperty = BindableProperty.Create(
        nameof(IsLoading),
        typeof(bool),
        typeof(VideoView),
        defaultValue: false);

    // 运行期被判定不可用的工厂（Attach 抛不支持 / 自报不健康）：重建链时直接跳过，避免无限重试。
    private readonly HashSet<Type> _failedFactories = new();
    private IMauiRenderSurface? _platformSurface;
    private IVideoRenderer? _renderer;
    private IMediaPlayer? _player;
    private Type? _activeFactoryType;
    private IServiceProvider? _services;
    private ILogger<VideoView>? _logger;
    // 必须保存委托实例：IRendererHealth.Unhealthy 退订时若用方法组，编译器生成的缓存委托匹配不上，
    // -= 会静默失效，导致已拆掉的渲染器仍能回调进来。
    private Action? _healthHandler;
    private bool _videoSinkSubscribed;
    private bool _disposed;

    /// <summary>初始化 <see cref="VideoView"/> 的新实例。</summary>
    public VideoView()
    {
        // 渲染器依赖 GPU 设备，默认给一个可见的占位高度，避免未设尺寸时被折叠为 0。
        HeightRequest = 240;
    }

    /// <summary>
    /// 测量：视频控件没有内在内容尺寸，必须显式占满给定约束。
    /// </summary>
    /// <param name="widthConstraint">可用宽度。</param>
    /// <param name="heightConstraint">可用高度。</param>
    /// <returns>期望尺寸。</returns>
    /// <remarks>
    /// <para><b>为什么必须重写</b>：<see cref="View"/> 的默认测量对「无内容」的视图返回零尺寸，
    /// 平台视图（Win2D <c>CanvasControl</c>）因此拿到 0 高度、<c>ReadyToDraw</c> 恒为 false，
    /// 绘制回调永远不产生内容——实测表现就是「有播放、无画面」。</para>
    /// <para><b>无限约束的处理</b>：放进 <c>ScrollView</c> 时高度约束是无穷大，
    /// 此时退回 <see cref="VisualElement.HeightRequest"/>（默认 240），否则会撑出无穷高度。</para>
    /// </remarks>
    protected override Size MeasureOverride(double widthConstraint, double heightConstraint)
    {
        double width = double.IsInfinity(widthConstraint)
            ? (WidthRequest > 0 ? WidthRequest : 320)
            : widthConstraint;
        double height = double.IsInfinity(heightConstraint)
            ? (HeightRequest > 0 ? HeightRequest : 240)
            : heightConstraint;

        return new Size(width, height);
    }

    /// <summary>已绑定的播放器。</summary>
    public IMediaPlayer? Player
    {
        get => (IMediaPlayer?)GetValue(PlayerProperty);
        set => SetValue(PlayerProperty, value);
    }

    /// <summary>渲染器偏好类型（按工厂类型名 <c>Contains</c> 匹配并置顶）。</summary>
    public Type? RendererType
    {
        get => (Type?)GetValue(RendererTypeProperty);
        set => SetValue(RendererTypeProperty, value);
    }

    /// <summary>画面适配方式（填充 / 信箱 / 裁剪）。</summary>
    public AspectRatioMode AspectRatioMode
    {
        get => (AspectRatioMode)GetValue(AspectRatioModeProperty);
        set => SetValue(AspectRatioModeProperty, value);
    }

    /// <summary>是否正在加载（打开 / 缓冲中）。</summary>
    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        private set => SetValue(IsLoadingProperty, value);
    }

    /// <summary>
    /// 宿主注入的 DI 服务容器，供本控件解析已注册的 <see cref="IVideoRendererFactory"/>。
    /// </summary>
    /// <remarks>
    /// 未注入时控件无法解析任何渲染器，视频不会上屏（不静默降级到某个隐式实现——
    /// 那会让「谁在渲染」不可判定）。请在页面构造时赋值 <c>MauiProgram</c> 暴露的 <c>IServiceProvider</c>。
    /// </remarks>
    public IServiceProvider? Services
    {
        get => _services;
        set
        {
            if (ReferenceEquals(_services, value))
                return;
            _services = value;
            _logger ??= value?.GetService<ILogger<VideoView>>();
            EnsurePresenter();
        }
    }

    /// <summary>当前生效的渲染器工厂类型（null = 尚未附加）。诊断用。</summary>
    public Type? ActiveRendererFactory => _activeFactoryType;

    // IRenderTarget 实现
    // 控件不是窗口、不是原生纹理：它是「合成树里的一个元素」，句柄语义由 IMauiRenderSurface 承载。
    // 因此 Type 取 Custom（既非 Window 也非 Texture），HandleType 取 None（没有原生句柄可交出去）。

    /// <inheritdoc/>
    RenderTargetType IRenderTarget.Type => RenderTargetType.Custom;

    /// <inheritdoc/>
    RenderHandleType IRenderTarget.HandleType => RenderHandleType.None;

    /// <inheritdoc/>
    object IRenderTarget.NativeHandle => this;

    /// <inheritdoc/>
    int IRenderTarget.Width => PixelWidth;

    /// <inheritdoc/>
    int IRenderTarget.Height => PixelHeight;

    /// <inheritdoc/>
    float IRenderTarget.Scale => RenderScale;

    // IMauiRenderSurface 实现

    /// <inheritdoc/>
    object IMauiRenderSurface.Canvas => _platformSurface?.Canvas
        ?? throw new InvalidOperationException(
            "平台画布尚未就绪：VideoView 尚未附加到平台视图树（或当前平台没有注册 VideoView 的 handler）。");

    /// <inheritdoc/>
    int IMauiRenderSurface.PixelWidth => PixelWidth;

    /// <inheritdoc/>
    int IMauiRenderSurface.PixelHeight => PixelHeight;

    /// <inheritdoc/>
    float IMauiRenderSurface.Scale => RenderScale;

    /// <inheritdoc/>
    AspectRatioMode IMauiRenderSurface.AspectRatio => AspectRatioMode;

    /// <inheritdoc/>
    void IMauiRenderSurface.RequestRedraw() => _platformSurface?.RequestRedraw();

    /// <summary>画布像素宽度（平台视图回报；未就绪时为 0）。</summary>
    internal int PixelWidth => _platformSurface?.PixelWidth ?? 0;

    /// <summary>画布像素高度（平台视图回报；未就绪时为 0）。</summary>
    internal int PixelHeight => _platformSurface?.PixelHeight ?? 0;

    /// <summary>
    /// 画布 DPI 缩放（平台视图回报；未就绪时为 1）。
    /// </summary>
    /// <remarks>
    /// 不能叫 <c>Scale</c>：<see cref="VisualElement.Scale"/> 是 MAUI 自带的变换缩放属性，
    /// 同名会构成成员隐藏（CS0108）。两者语义也不同——那个是元素变换，这个是 DPI 密度。
    /// </remarks>
    internal float RenderScale => _platformSurface is { Scale: > 0 } s ? s.Scale : 1f;

    /// <summary>
    /// 平台视图就绪时由 handler 调用：登记画布并建立渲染器链。
    /// </summary>
    /// <param name="surface">平台画布宿主（Windows 上由 Win2D 支持）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> 为 null。</exception>
    internal void AttachPlatformSurface(IMauiRenderSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        _platformSurface = surface;
        EnsurePresenter();
    }

    /// <summary>平台视图销毁时由 handler 调用：先拆渲染器，再丢掉画布引用。</summary>
    internal void DetachPlatformSurface()
    {
        DetachRenderer();
        _platformSurface = null;
    }

    /// <summary>
    /// 释放播放器与渲染器（同步路径）。
    /// </summary>
    /// <remarks>MAUI 的 <see cref="VisualElement"/> 生命周期由 handler 驱动，本方法只清媒体侧资源。</remarks>
    public void DisposeMedia()
    {
        if (_disposed)
            return;
        _disposed = true;
        DetachPlayer();
        DetachRenderer();
    }
}
