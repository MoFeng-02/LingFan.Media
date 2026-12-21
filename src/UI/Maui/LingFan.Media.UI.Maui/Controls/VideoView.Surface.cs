using LingFan.Media.Abstractions;

namespace LingFan.Media.UI.Maui;

// VideoView 的渲染目标与宿主表面职责段（部分类，按职责拆分，编译期等价）。
// 属性与生命周期在主文件；渲染器回退链在 RendererChain 段；播放器绑定与帧投递在 PlayerBinding 段。
public sealed partial class VideoView
{
    // 外部订阅者缓存：宿主表面更换时订阅要随迁到新表面，否则订阅者会静默丢失。
    private EventHandler? _availabilitySubscribers;

    // IRenderTarget 实现
    // 控件不是窗口、不是原生纹理：它是「合成树里的一个元素」，句柄语义由 IMauiRenderSurface 承载。
    // 因此 Type 取 Custom（既非 Window 也非 Texture），句柄类型完全委派给平台视图——
    // Windows 平台视图报 None（渲染器经 Canvas 画进合成表面），
    // Android 平台视图报 Pointer（渲染器经 ANativeWindow* 建 EGL 窗口表面），
    // Apple 平台视图报 Surface（渲染器经 CAMetalLayer* 直接上屏）。
    // 这样「平台差异」只存在于平台实现里，本类不含任何平台分支。

    /// <inheritdoc/>
    RenderTargetType IRenderTarget.Type => RenderTargetType.Custom;

    /// <inheritdoc/>
    RenderHandleType IRenderTarget.HandleType => _platformSurface?.HandleType ?? RenderHandleType.None;

    /// <inheritdoc/>
    /// <remarks>
    /// <see cref="RenderHandleType.Pointer"/> 时返回平台视图的原生窗口指针（Android 为 <c>ANativeWindow*</c>，装箱为 <see cref="IntPtr"/>）；
    /// <see cref="RenderHandleType.Surface"/> 时返回平台视图提供的表面指针（Apple 为 <c>CAMetalLayer*</c>）；
    /// 其余情况返回控件自身——渲染器走画布通道时本就不读它，返回 <c>this</c> 能让「误读句柄」立刻暴露
    /// （<c>is IntPtr</c> 判假时 Attach 抛异常），而不是拿到一个看起来合法的 0。
    /// </remarks>
    object IRenderTarget.NativeHandle => _platformSurface switch
    {
        { HandleType: RenderHandleType.Pointer or RenderHandleType.Surface } surface => surface.NativeHandle,
        _ => this,
    };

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
    bool IMauiRenderSurface.IsAvailable => _platformSurface?.IsAvailable ?? false;

    /// <inheritdoc/>
    RenderHandleType IMauiRenderSurface.HandleType => _platformSurface?.HandleType ?? RenderHandleType.None;

    /// <inheritdoc/>
    nint IMauiRenderSurface.NativeHandle => _platformSurface?.NativeHandle ?? 0;

    /// <inheritdoc/>
    event EventHandler? IMauiRenderSurface.AvailabilityChanged
    {
        // 控件本身是「宿主表面的宿主」：渲染器从 Attach 拿到的 IRenderTarget 就是本控件，
        // 它若想订阅可用性变化，会走 IMauiRenderSurface.AvailabilityChanged。
        // 订阅者先缓存再透传给当前平台视图；换宿主时由 Attach/Detach 负责随迁，
        // 避免「表面一换、外部订阅静默丢失」。
        add
        {
            _availabilitySubscribers += value;
            if (_platformSurface is { } surface)
                surface.AvailabilityChanged += value;
        }
        remove
        {
            _availabilitySubscribers -= value;
            if (_platformSurface is { } surface)
                surface.AvailabilityChanged -= value;
        }
    }

    /// <inheritdoc/>
    /// <remarks>显式实现基础契约 <see cref="IRenderTargetRedrawRequest"/>：
    /// <see cref="IMauiRenderSurface"/> 的重绘成员即由其继承，故无需再写一份。</remarks>
    void IRenderTargetRedrawRequest.RequestRedraw() => _platformSurface?.RequestRedraw();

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
    /// <param name="surface">平台画布宿主（Windows 上是 Win2D 控件，Android 上是 TextureView）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="surface"/> 为 null。</exception>
    /// <remarks>
    /// <para><b>为什么要订阅 <see cref="IMauiRenderSurface.AvailabilityChanged"/></b>：
    /// Android 的 <c>TextureView</c> 在 <c>SurfaceTexture</c> 就绪前拿不到 <c>ANativeWindow*</c>，
    /// 而该就绪是框架异步回调。若此时就去 <c>Attach</c>，渲染器必然抛异常并被拉黑，
    /// 等表面真就绪时已无渲染器可用。因此控件必须「等信号再建链」。</para>
    /// <para><b>为什么是重建而不是增量</b>：表面失效后句柄与缓冲尺寸都可能已变，
    /// 增量修补容易留下按旧尺寸创建的 EGL 表面（表现为画面拉伸或只画一角）。重建代价仅一次 Attach。</para>
    /// </remarks>
    internal void AttachPlatformSurface(IMauiRenderSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);

        // 换宿主：先摘旧的（含退订），再挂新的。
        if (_platformSurface is { } previous && !ReferenceEquals(previous, surface))
            DetachPlatformSurface();

        _platformSurface = surface;
        // 必须保存委托实例：方法组 -= 匹配不上编译器生成的缓存委托，会静默失效。
        _surfaceAvailabilityHandler ??= OnSurfaceAvailabilityChanged;
        surface.AvailabilityChanged += _surfaceAvailabilityHandler;

        // 外部订阅者随迁到新表面。
        if (_availabilitySubscribers is { } subscribers)
            surface.AvailabilityChanged += subscribers;

        EnsurePresenter();
    }

    /// <summary>平台视图销毁时由 handler 调用：先拆渲染器，再丢掉画布引用。</summary>
    internal void DetachPlatformSurface()
    {
        if (_platformSurface is { } surface)
        {
            if (_surfaceAvailabilityHandler != null)
                surface.AvailabilityChanged -= _surfaceAvailabilityHandler;
            if (_availabilitySubscribers is { } subscribers)
                surface.AvailabilityChanged -= subscribers;
        }

        DetachRenderer();
        _platformSurface = null;
    }

    /// <summary>
    /// 宿主表面的可绘制性变化：拆除当前渲染器并按新句柄重建。
    /// </summary>
    /// <remarks>
    /// 事件可能来自平台回调线程（Android <c>SurfaceTextureListener</c> 在 UI 线程，但不保证），
    /// 一律编组到 UI 线程再动渲染器链。
    /// </remarks>
    private void OnSurfaceAvailabilityChanged(object? sender, EventArgs e)
    {
        Dispatcher.Dispatch(() =>
        {
            if (_disposed)
                return;

            DetachRenderer();
            EnsurePresenter();
        });
    }
}
