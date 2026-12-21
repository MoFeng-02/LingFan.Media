using CoreAnimation;
using CoreGraphics;
using Foundation;
using ObjCRuntime;
using UIKit;

namespace LingFan.Media.UI.Maui.Platforms.Apple;

/// <summary>
/// Apple 平台视图（iOS / Mac Catalyst 共用）：以 <see cref="CAMetalLayer"/> 为后备图层的 <see cref="UIView"/>，
/// 把该图层的原生指针以 <see cref="IMauiRenderSurface"/> 的身份交给 Metal 渲染器。
/// </summary>
/// <remarks>
/// <para><b>无空域</b>：Metal 直接渲染到本视图的 <c>CAMetalLayer</c>，由 UIKit / Core Animation 与其它控件一起合成，
/// 不创建独立窗口，因此其它 MAUI 控件可自由叠加。</para>
/// <para><b>句柄形态</b>：报 <see cref="RenderHandleType.Surface"/>，<see cref="NativeHandle"/> 是 <c>CAMetalLayer*</c>。
/// 不走 <see cref="RenderHandleType.Pointer"/>：那个路径给的是 macOS 的 NSView*，而 UIView* 不携带渲染目标语义。</para>
/// <para><b>就绪判定</b>：视图完成首次布局且像素尺寸为正才算可用；尺寸变化会触发
/// <see cref="AvailabilityChanged"/>，让控件按新的像素尺寸重建渲染器链（Metal 上下文的 drawableSize 在 Attach 时设置）。</para>
/// <para><b>所有权</b>：图层是视图自己的后备图层，由 UIKit 随视图释放；本类不额外持有引用。
/// 渲染器只在 Attach 期间借用 <see cref="NativeHandle"/>，不得释放。</para>
/// <para><b>线程</b>：构造、布局与可用性变更通知都在 UI 线程。</para>
/// </remarks>
public sealed class MauiVideoPlatformView : UIView, IMauiRenderSurface
{
    private readonly ILogger? _logger;
    private int _pixelWidth;
    private int _pixelHeight;
    private float _scale = 1f;
    private bool _released;

    /// <summary>初始化 <see cref="MauiVideoPlatformView"/> 的新实例。</summary>
    /// <param name="logger">日志（可为 null）。</param>
    public MauiVideoPlatformView(ILogger? logger)
    {
        _logger = logger;
        Opaque = true;
        BackgroundColor = UIColor.Black;
    }

    /// <summary>
    /// 指定 UIKit 创建本视图时使用的后备图层类型：<see cref="CAMetalLayer"/>。
    /// </summary>
    /// <returns><see cref="CAMetalLayer"/> 的 Objective-C 类对象。</returns>
    /// <remarks>
    /// <see cref="ExportAttribute"/> 把该静态方法注册为 Objective-C 类方法 <c>+layerClass</c>；
    /// UIKit 在视图创建时调用它来决定后备图层类型。
    /// </remarks>
    [Export("layerClass")]
    public static Class LayerClass() => new(typeof(CAMetalLayer));

    /// <inheritdoc/>
    object IMauiRenderSurface.Canvas => this;

    /// <inheritdoc/>
    public int PixelWidth => _pixelWidth;

    /// <inheritdoc/>
    public int PixelHeight => _pixelHeight;

    /// <inheritdoc/>
    float IMauiRenderSurface.Scale => _scale;

    /// <inheritdoc/>
    public AspectRatioMode AspectRatio { get; set; } = AspectRatioMode.Uniform;

    /// <inheritdoc/>
    public bool IsAvailable => !_released && _pixelWidth > 0 && _pixelHeight > 0;

    /// <inheritdoc/>
    /// <remarks>渲染目标直接是后备的 <see cref="CAMetalLayer"/>，渲染器经 Surface 句柄取得它。</remarks>
    public RenderHandleType HandleType => RenderHandleType.Surface;

    /// <inheritdoc/>
    /// <remarks>后备 <c>CAMetalLayer*</c>；未就绪或已释放时返回 0。</remarks>
    public nint NativeHandle => _released ? nint.Zero : (nint)Layer.Handle;

    /// <inheritdoc/>
    public event EventHandler? AvailabilityChanged;

    /// <inheritdoc/>
    /// <remarks>
    /// Metal 渲染器在每帧 <c>Present</c> 内自行提交命令缓冲并 <c>presentDrawable:</c>，
    /// 不依赖 UIKit 的绘制回调；本方法无需触发额外重绘。
    /// </remarks>
    public void RequestRedraw()
    {
    }

    /// <summary>
    /// 释放宿主表面：标记为已释放并清零像素尺寸。由 handler 在渲染器 Detach 之后调用。
    /// </summary>
    /// <remarks>后备图层随本视图释放，无需也不应在此单独释放。</remarks>
    public void ReleaseResources()
    {
        if (_released)
            return;
        _released = true;
        _pixelWidth = 0;
        _pixelHeight = 0;
    }

    /// <inheritdoc/>
    public override void LayoutSubviews()
    {
        base.LayoutSubviews();

        if (_released)
            return;

        CGRect bounds = Bounds;
        var scaleValue = TraitCollection.DisplayScale;
        if (scaleValue <= 0)
            scaleValue = ContentScaleFactor;
        if (scaleValue <= 0)
            scaleValue = 1;
        float scale = (float)scaleValue;

        // 后备图层的位置与尺寸由 UIKit 随视图布局维护；这里只同步内容缩放，
        // 不改 layer.Frame（它的坐标系是父图层，写成本地 bounds 会错位）。
        Layer.ContentsScale = scaleValue;

        int width = Math.Max(0, (int)Math.Round((double)bounds.Width * scale));
        int height = Math.Max(0, (int)Math.Round((double)bounds.Height * scale));

        if (width == _pixelWidth && height == _pixelHeight && Math.Abs(scale - _scale) < 0.001f)
            return;

        bool wasAvailable = IsAvailable;
        _scale = scale;
        _pixelWidth = width;
        _pixelHeight = height;

        if (IsAvailable || wasAvailable)
        {
            _logger?.LogDebug(
                "Apple 平台表面布局变化：{W}x{H}（缩放 {Scale:F2}，可用={Available}）。",
                _pixelWidth, _pixelHeight, _scale, IsAvailable);
            RaiseAvailabilityChanged();
        }
    }

    private void RaiseAvailabilityChanged()
    {
        try
        {
            AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            // 订阅方（控件）重建链失败不能把异常抛回 UIKit 的布局回调。
            _logger?.LogWarning(ex, "Apple 平台表面可用性变更通知的订阅方抛出异常。");
        }
    }
}
