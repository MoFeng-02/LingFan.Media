using Android.OS;
using Android.Views;
using LingFan.Media.Abstractions;
using LingFan.Media.Platforms.Android;
using AndroidView = Android.Views.View;
using FrameLayout = Android.Widget.FrameLayout;

namespace LingFan.Media.Maui.Platforms.Android;

/// <summary>
/// Android 平台视图：一个装 <see cref="TextureView"/> 的 <see cref="FrameLayout"/>，
/// 把这块表面以 <see cref="IMauiRenderSurface"/> 的身份交给渲染器。
/// </summary>
/// <remarks>
/// <para><b>为什么是 <see cref="TextureView"/> 而不是 SurfaceView</b>：<c>SurfaceView</c> 由
/// SurfaceFlinger 在独立合成层上打洞（挖孔），Z 序固定、无法被其它控件正常覆盖，且变换（缩放/旋转/透明度）
/// 需要额外处理。而 <c>TextureView</c> 的内容是 View 树内的普通纹理，随窗口一起合成，
/// 因此天然无空域，可以自由叠加 MAUI 控件。</para>
/// <para><b>零拷贝链路</b>：<c>TextureView.SurfaceTexture</c> 经
/// <c>android.view.Surface</c> 转 <c>ANativeWindow*</c> 交给 GLES 渲染器做
/// <c>eglCreateWindowSurface</c>；解码侧的 AHardwareBuffer 帧经 EGLImage 导入为 GL 纹理后
/// 直接采样绘制到该窗口，全程不经 CPU。</para>
/// <para><b>必须重写 <see cref="OnMeasure"/></b>：MAUI 的 <c>ViewHandler</c> 用
/// <b>平台视图自己的 Measure 结果</b>当作期望尺寸，而裸 <see cref="FrameLayout"/> 的子控件
/// （MatchParent 的 TextureView）没有内在尺寸，测出来就是 <c>0x0</c>——于是控件永远拿不到尺寸、
/// 渲染器 <c>Attach</c> 必抛「渲染目标尺寸无效：0x0」并被回退链永久拉黑，画面永远黑。
/// 这与 Windows 侧重写 <c>MeasureOverride</c> 是同一个坑的两面。</para>
/// <para><b>就绪判定为什么不能只看 SurfaceTexture 回调</b>：系统的
/// <c>OnSurfaceTextureAvailable</c> 首次回调常带 <c>0x0</c>（此时布局尚未完成），
/// 而后续的 <c>OnSurfaceTextureSizeChanged</c> 在 MAUI 的布局流程下不一定再触发。
/// 故尺寸以本视图自己的 <see cref="OnSizeChanged"/> 为准。</para>
/// <para><b>为什么是 public</b>：它出现在 <see cref="VideoViewHandler"/>（public）的泛型参数与
/// <c>CreatePlatformView</c> 返回类型上，可访问性必须不低于 handler（CS0050/CS0051）。</para>
/// <para><b>AOT 兼容</b>：sealed、无反射；JNI 引用经显式局部引用管理。</para>
/// </remarks>
public sealed partial class MauiVideoPlatformView : FrameLayout, IMauiRenderSurface, TextureView.ISurfaceTextureListener
{
    /// <summary>ANativeWindow 的 RGBA_8888 像素格式（NDK <c>WINDOW_FORMAT_RGBA_8888</c>）。</summary>
    private const int WindowFormatRgba8888 = 1;

    private readonly TextureView _textureView;
    private readonly ILogger? _logger;

    private nint _window;
    private bool _released;
    private bool _published;
    private int _publishedWidth;
    private int _publishedHeight;
    private int _redrawRequestCount;
    private bool _measuredOnce;

    /// <summary>初始化 <see cref="MauiVideoPlatformView"/> 的新实例。</summary>
    /// <param name="context">Android 上下文（由 MAUI handler 传入）。</param>
    /// <param name="logger">日志（可为 null）。</param>
    public MauiVideoPlatformView(global::Android.Content.Context context, ILogger? logger)
        : base(context)
    {
        _logger = logger;
        _textureView = new TextureView(context)
        {
            SurfaceTextureListener = this,
        };

        AddView(_textureView, new LayoutParams(LayoutParams.MatchParent, LayoutParams.MatchParent));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Android 走「原生窗口通道」：渲染器不通过这个成员取画布，
    /// 而是用 <see cref="NativeHandle"/> 拿 <c>ANativeWindow*</c> 自建 EGL 表面。
    /// 返回 <see cref="TextureView"/> 本体，供需要 Java 侧对象的高级场景（如截图）使用。
    /// </remarks>
    object IMauiRenderSurface.Canvas => _textureView;

    /// <inheritdoc/>
    public int PixelWidth { get; private set; }

    /// <inheritdoc/>
    public int PixelHeight { get; private set; }

    /// <inheritdoc/>
    /// <remarks>
    /// 显式实现而非 public 属性：<c>Android.Views.View.Scale</c> 是视图变换缩放，
    /// 同名 public 成员会构成成员隐藏（CS0108）。两者语义不同（那个是视图变换，这个是 DPI 密度）。
    /// </remarks>
    float IMauiRenderSurface.Scale => Resources?.DisplayMetrics?.Density ?? 1f;

    /// <inheritdoc/>
    public AspectRatioMode AspectRatio { get; set; } = AspectRatioMode.Uniform;

    /// <inheritdoc/>
    /// <remarks>三重条件缺一不可：窗口已拿到、尺寸为正、未释放。</remarks>
    public bool IsAvailable => _window != nint.Zero && !_released && PixelWidth > 0 && PixelHeight > 0;

    /// <inheritdoc/>
    /// <remarks>
    /// <see cref="RenderHandleType.Pointer"/>：渲染器经 <see cref="NativeHandle"/> 取
    /// <c>ANativeWindow*</c>，用 <c>eglCreateWindowSurface</c> 直接绑定到这块纹理表面。
    /// </remarks>
    public RenderHandleType HandleType => RenderHandleType.Pointer;

    /// <inheritdoc/>
    /// <remarks>就绪时承载 <c>ANativeWindow*</c>（本视图持有一份引用）；未就绪或已释放时返回 0。</remarks>
    public nint NativeHandle => _window;

    /// <inheritdoc/>
    public event EventHandler? AvailabilityChanged;

    /// <inheritdoc/>
    /// <remarks>
    /// <para><b>必须重绘</b>：<c>eglSwapBuffers</c> 只是把新缓冲排进 <c>SurfaceTexture</c> 的生产者队列，
    /// 消费端（<c>TextureView</c>）要在自己的 <c>draw()</c> 里调 <c>updateTexImage()</c> 才会取走新帧。
    /// 视图树没有脏区时不重绘，于是帧进了队列却永远不上屏（像素已写入、交换缓冲无错、画面全黑）。</para>
    /// <para>因此每帧都要 invalidate 一次；重复调用由 Android 的绘制调度合并，不会放大开销。</para>
    /// </remarks>
    public void RequestRedraw()
    {
        if (_released)
            return;

        // 诊断取证：前 3 次重绘请求记录线程与投递方式，用于区分「请求没到」与「到了没上屏」。
        _redrawRequestCount++;
        if (_redrawRequestCount <= 3)
        {
            _logger?.LogInformation(
                "TextureView 重绘请求第 {N} 次：UI 线程={OnUi}，窗口=0x{W:X}。",
                _redrawRequestCount, Looper.MyLooper() == Looper.MainLooper, _window);
        }

        // 渲染线程调用时必须编组：Android 视图操作只能在 UI 线程。
        if (Looper.MyLooper() == Looper.MainLooper)
        {
            _textureView.Invalidate();
            return;
        }

        try
        {
            _textureView.Post(() =>
            {
                if (!_released)
                    _textureView.Invalidate();
            });
        }
        catch (Exception ex)
        {
            // 编组失败不能把异常抛回渲染线程（会打断 Present 的帧流）。
            _logger?.LogDebug(ex, "投递 TextureView 重绘失败（本帧不上屏，下一帧重试）。");
        }
    }

    /// <summary>
    /// 释放原生窗口引用。由 handler 在断开连接时调用，必须在渲染器 Detach 之后。
    /// </summary>
    public void ReleaseDevice()
    {
        if (_released)
            return;
        _released = true;

        ReleaseWindow();

        _textureView.SurfaceTextureListener = null;
        RemoveView(_textureView);
    }

    /// <inheritdoc/>
    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        _logger?.LogInformation("平台视图已附加到窗口（IsHardwareAccelerated={Hw}）。", IsHardwareAccelerated);
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromWindow()
    {
        _logger?.LogInformation("平台视图已从窗口分离。");
        base.OnDetachedFromWindow();
    }

    /// <summary>
    /// 按约束铺满测量：裸容器没有内在尺寸，不铺满则测出 0x0，控件拿不到尺寸。
    /// </summary>
    /// <param name="widthMeasureSpec">宽度测量规格。</param>
    /// <param name="heightMeasureSpec">高度测量规格。</param>
    /// <remarks>
    /// 与 Windows 侧 <c>VideoView.MeasureOverride</c> 同构：有限约束就占满，
    /// 不受限（滚动容器）时退回 <see cref="AndroidView.SuggestedMinimumWidth"/> 等最小值，
    /// 保证永远不给渲染器一个零尺寸目标。
    /// </remarks>
    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int width = ResolveSpec(widthMeasureSpec, SuggestedMinimumWidth);
        int height = ResolveSpec(heightMeasureSpec, SuggestedMinimumHeight);

        if (!_measuredOnce)
        {
            _measuredOnce = true;
            _logger?.LogInformation("平台视图首次测量：{W}x{H}。", width, height);
        }

        SetMeasuredDimension(width, height);

        // 子控件（TextureView）按同样尺寸测量，避免它自己再测出 0。
        int childWidthSpec = MeasureSpec.MakeMeasureSpec(width, MeasureSpecMode.Exactly);
        int childHeightSpec = MeasureSpec.MakeMeasureSpec(height, MeasureSpecMode.Exactly);
        _textureView.Measure(childWidthSpec, childHeightSpec);
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(int width, int height, int oldWidth, int oldHeight)
    {
        base.OnSizeChanged(width, height, oldWidth, oldHeight);

        PixelWidth = Math.Max(0, width);
        PixelHeight = Math.Max(0, height);

        _logger?.LogDebug(
            "平台视图尺寸变化：{OldW}x{OldH} 变为 {W}x{H}（子视图 {CW}x{CH}）。",
            oldWidth, oldHeight, width, height, _textureView.Width, _textureView.Height);
        TryPublishSurface("尺寸变化");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// MAUI 的期望尺寸探测会以 UNSPECIFIED 规格测量本视图，裸容器在该规格下退回最小值 0，
    /// 子 TextureView 随之被测成 0x0；而 FrameLayout 按子视图测量尺寸布局，0 不会因后续 Layout 自愈。
    /// 子视图没有真实尺寸就不参与绘制，SurfaceTexture 永不创建、就绪回调永不来。
    /// 故这里显式把 TextureView 铺满本视图的实际边界，与测量规格无关。
    /// </remarks>
    protected override void OnLayout(bool changed, int left, int top, int right, int bottom)
    {
        base.OnLayout(changed, left, top, right, bottom);
        _textureView.Layout(0, 0, right - left, bottom - top);
    }

    /// <inheritdoc/>
    public void OnSurfaceTextureAvailable(global::Android.Graphics.SurfaceTexture surface, int width, int height)
    {
        _logger?.LogInformation("TextureView 表面可用回调：{W}x{H}。", width, height);

        if (_window == nint.Zero)
        {
            _window = AcquireWindow(surface);
            if (_window == nint.Zero)
            {
                _logger?.LogWarning("无法从 SurfaceTexture 取得 ANativeWindow，渲染器链不会被建立。");
                return;
            }
        }

        // 尺寸以本视图的 OnSizeChanged 为准；这里的回调尺寸可能还是 0x0。
        TryPublishSurface("表面可用");
    }

    /// <inheritdoc/>
    public bool OnSurfaceTextureDestroyed(global::Android.Graphics.SurfaceTexture surface)
    {
        _logger?.LogInformation("TextureView 表面销毁。");

        ReleaseWindow();
        PixelWidth = 0;
        PixelHeight = 0;
        _published = false;

        // 表面没了，可用性必然翻转：通知控件拆链（此时 IsAvailable 已为 false）。
        RaiseAvailabilityChanged();

        // 返回 true 表示「由本回调负责释放 SurfaceTexture」，避免系统与本地双重释放。
        return true;
    }

    /// <inheritdoc/>
    public void OnSurfaceTextureSizeChanged(global::Android.Graphics.SurfaceTexture surface, int width, int height)
    {
        // 尺寸以本视图的 OnSizeChanged 为准，这里只做日志（该回调在 MAUI 布局下不一定触发）。
        _logger?.LogDebug("TextureView 尺寸回调：{W}x{H}（当前记录 {PW}x{PH}）。", width, height, PixelWidth, PixelHeight);
    }

    /// <inheritdoc/>
    public void OnSurfaceTextureUpdated(global::Android.Graphics.SurfaceTexture surface)
    {
        // 每帧都会回调（生产侧更新），与上屏无关，不做处理。
    }

    /// <summary>
    /// 在满足全部条件时把表面交给渲染器；尺寸变化时也通知重建（EGL 表面尺寸需跟着变）。
    /// </summary>
    /// <param name="reason">触发原因（仅用于日志）。</param>
    private void TryPublishSurface(string reason)
    {
        if (!IsAvailable)
        {
            _logger?.LogDebug(
                "表面{Reason}但尚不可用（窗口={HasWindow}，尺寸={W}x{H}）。",
                reason, _window != nint.Zero, PixelWidth, PixelHeight);
            return;
        }

        // 缓冲几何必须与视图尺寸一致，否则交换缓冲会失败或画面被裁切。
        int rc = TextureViewInterop.SetBuffersGeometry(_window, PixelWidth, PixelHeight, WindowFormatRgba8888);
        if (rc != 0)
        {
            _logger?.LogWarning("设置 ANativeWindow 缓冲几何失败，code={Code}（改用 SurfaceTexture 默认尺寸）。", rc);
        }

        if (_published && _publishedWidth == PixelWidth && _publishedHeight == PixelHeight)
            return;

        bool sizeChanged = _published;

        _published = true;
        _publishedWidth = PixelWidth;
        _publishedHeight = PixelHeight;

        _logger?.LogInformation(
            "表面{Reason}且已就绪：{W}x{H}（{Kind}），交给渲染器建链。",
            reason, PixelWidth, PixelHeight, sizeChanged ? "尺寸变化需重建" : "首次就绪");

        RaiseAvailabilityChanged();
    }

    private void RaiseAvailabilityChanged()
    {
        try
        {
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // 订阅方（控件）重建链失败不能把异常抛回 Android 的回调线程。
            _logger?.LogWarning(ex, "表面可用性变更通知的订阅方抛出异常。");
        }
    }

    /// <summary>
    /// 从测量规格解析出实际尺寸：有限约束取约束值，不受限时退回最小值。
    /// </summary>
    /// <param name="spec">测量规格。</param>
    /// <param name="minimum">不受限时的最小尺寸。</param>
    /// <returns>测量出的像素尺寸。</returns>
    private static int ResolveSpec(int spec, int minimum)
    {
        MeasureSpecMode mode = MeasureSpec.GetMode(spec);
        int size = MeasureSpec.GetSize(spec);

        return mode switch
        {
            MeasureSpecMode.Unspecified => Math.Max(minimum, 0),
            _ => Math.Max(size, minimum),
        };
    }

    /// <summary>
    /// 从 <see cref="global::Android.Graphics.SurfaceTexture"/> 取得 <c>ANativeWindow*</c>。
    /// </summary>
    /// <param name="surface">系统传入的 SurfaceTexture。</param>
    /// <returns>已持有一份引用的窗口指针；失败返回 0。</returns>
    /// <remarks>
    /// <para><c>ANativeWindow_fromSurface</c> 返回的指针<b>自带 +1 引用</b>，本视图就是这份引用的所有者，
    /// 在 <see cref="ReleaseWindow"/> 里用 <see cref="TextureViewInterop.Release"/> 抵消。</para>
    /// <para><b>不要在这里调 <see cref="TextureViewInterop.Attach"/></b>：它会再 acquire 一次，
    /// 而配套的 <c>Detach</c> 只 release 一次，净效果是多留一份引用，造成窗口泄漏。
    /// 释放必须与获取方式严格配对。</para>
    /// <para>包裹的 <see cref="global::Android.Views.Surface"/> 只用于取值，出作用域即释放，
    /// 不影响原生窗口引用计数。</para>
    /// </remarks>
    private nint AcquireWindow(global::Android.Graphics.SurfaceTexture surface)
    {
        try
        {
            using var javaSurface = new global::Android.Views.Surface(surface);

            nint env = global::Java.Interop.JniEnvironment.EnvironmentPointer;
            nint window = TextureViewInterop.FromSurface(env, javaSurface.Handle);

            if (window == nint.Zero)
                return nint.Zero;

            _logger?.LogDebug("已取得 ANativeWindow：0x{Window:X}。", window);
            return window;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "从 SurfaceTexture 提取 ANativeWindow 失败。");
            return nint.Zero;
        }
    }

    private void ReleaseWindow()
    {
        if (_window == nint.Zero)
            return;

        try
        {
            // 与 FromSurface 严格配对：那份 +1 引用用 Release 抵消，不走 Attach/Detach。
            TextureViewInterop.Release(_window);
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "释放 ANativeWindow 引用时出错（不影响后续重建）。");
        }

        _window = nint.Zero;
    }
}
