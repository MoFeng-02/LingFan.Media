using LingFan.Media.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace LingFan.Media.UI.Maui;

// VideoView 的渲染器回退链职责段（部分类，按职责拆分，编译期等价）。
// 工厂解析 / 偏好前置 / 异常驱动回退 / 运行期不健康拉黑重建；属性与生命周期在主文件。
public sealed partial class VideoView
{
    /// <summary>
    /// 按 DI 注册顺序建立渲染器链：逐个 <c>Create()</c> + <c>Attach(this)</c>，
    /// 任一环节抛异常即回退到下一个工厂。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么是「异常驱动」而不是「能力探测」</b>：渲染器能否在本宿主上工作，
    /// 取决于它拿到的宿主表面类型（<see cref="IMauiRenderSurface"/>）与 GPU 设备是否匹配，
    /// 这两件事只有 <c>Attach</c> 时才知道。契约规定平台不支持必须抛
    /// <see cref="NotSupportedException"/>（而不是静默降级），因此 <c>Attach</c> 抛异常即等于
    /// 「本渲染器在此宿主不可用」，回退到下一个是唯一正确处理。</para>
    /// <para><b>不拉黑 <see cref="NotSupportedException"/></b>：它与「GPU 设备丢失」不同——
    /// 前者是本宿主永久不支持（拉黑可省掉每次重建的重复尝试），后者是运行期故障（需要重试）。
    /// 两者都进 <c>_failedFactories</c>，但只有 <see cref="IRendererHealth"/> 信号才代表后者。</para>
    /// <para><b>异步策略</b>：sync——工厂 <c>Create()</c> 与 <c>Attach()</c> 均为同步配置动作，无 I/O。</para>
    /// </remarks>
    private void EnsurePresenter()
    {
        if (_renderer != null || _disposed)
            return;

        // 没有平台画布就没有宿主表面，任何渲染器都无法 Attach。
        if (_platformSurface is null)
            return;

        // 表面尚未就绪（Android TextureView 的 SurfaceTexture 是异步回调就绪的）：
        // 此刻 Attach 必然抛异常并被拉黑，等真就绪时已无渲染器可用。等 AvailabilityChanged 再建链。
        if (!_platformSurface.IsAvailable)
        {
            _logger?.LogDebug("平台表面尚未就绪，推迟建立渲染器链（等待 AvailabilityChanged）。");
            return;
        }

        if (_services is null)
        {
            _logger?.LogWarning(
                "VideoView.Services 未注入：无法解析 IVideoRendererFactory，视频不会上屏。" +
                "请在页面构造时把 MauiProgram 的 IServiceProvider 赋给 VideoView.Services。");
            return;
        }

        var factories = new List<IVideoRendererFactory>(_services.GetServices<IVideoRendererFactory>());

        // 偏好类型前置：按工厂类型名匹配（与 Avalonia 层同一约定），避免为类型检查而提前 Create。
        if (RendererType is { } preferred)
        {
            for (int i = 0; i < factories.Count; i++)
            {
                if (factories[i].GetType().Name.Contains(preferred.Name, StringComparison.Ordinal))
                {
                    var pref = factories[i];
                    factories.RemoveAt(i);
                    factories.Insert(0, pref);
                    break;
                }
            }
        }

        foreach (var factory in factories)
        {
            if (_failedFactories.Contains(factory.GetType()))
                continue;

            try
            {
                var renderer = factory.Create();
                renderer.Attach(this);
                _activeFactoryType = factory.GetType();
                if (renderer is IRendererHealth health)
                {
                    // Unhealthy 事件不带 sender，只能靠 lambda 捕获被订阅的渲染器实例来判定事件归属。
                    var source = renderer;
                    _healthHandler = () => OnRendererUnhealthy(source);
                    health.Unhealthy += _healthHandler;
                }

                _renderer = renderer;
                _logger?.LogInformation(
                    "MAUI VideoView 渲染器已就绪：{Factory}（{Width}x{Height} @ {Scale:F2}x）。",
                    factory.GetType().Name, PixelWidth, PixelHeight, RenderScale);

                // 渲染器就绪后才谈得上收帧。
                UpdateVideoSinkSubscription();
                return;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex,
                    "IVideoRendererFactory（{Factory}）创建/附加失败，回退到下一个渲染器。",
                    factory.GetType().Name);
            }
        }

        _logger?.LogError(
            "所有 IVideoRendererFactory 均无法在本宿主上工作：视频不会上屏。" +
            "已注册 {Count} 个工厂，全部失败或已被拉黑。", factories.Count);
    }

    /// <summary>
    /// 渲染器自报不健康：拉黑该工厂并在 UI 线程重建渲染器链。
    /// </summary>
    /// <param name="source">上报事件的渲染器实例。</param>
    /// <remarks>
    /// <para><b>归属校验</b>：<see cref="IRendererHealth.Unhealthy"/> 是单次信号且不带 sender，
    /// 迟到的事件可能来自已被替换的旧渲染器。用 <c>ReferenceEquals</c> 确认来源仍是当前实例，
    /// 否则会误把新渲染器的工厂拉黑（与 Avalonia 层同一处理）。</para>
    /// <para><b>线程</b>：事件可能来自渲染线程，切回 UI 线程再动渲染器链。</para>
    /// </remarks>
    private void OnRendererUnhealthy(IVideoRenderer source)
    {
        if (!ReferenceEquals(source, _renderer))
            return;

        Dispatcher.Dispatch(() =>
        {
            if (!ReferenceEquals(source, _renderer))
                return;

            if (_activeFactoryType is { } ft)
            {
                _failedFactories.Add(ft);
                _logger?.LogWarning("渲染器 {Factory} 自报不健康，已拉黑并重建渲染器链。", ft.Name);
            }

            DetachRenderer();
            EnsurePresenter();
        });
    }

    /// <summary>拆除当前渲染器（依次退订健康事件、Detach、Dispose）。</summary>
    /// <remarks>
    /// 顺序不可换：先退订再 Dispose，否则渲染器在 Dispose 过程中上报的 Unhealthy
    /// 会打到已经换掉的新实例上（若 _renderer 已置空则无害，但退订仍能省掉一次无谓编组）。
    /// </remarks>
    private void DetachRenderer()
    {
        var renderer = _renderer;
        if (renderer is null)
            return;

        if (renderer is IRendererHealth health && _healthHandler != null)
        {
            // 必须用保存的委托实例退订：方法组 -= 匹配不上编译器生成的缓存委托，会静默失效。
            health.Unhealthy -= _healthHandler;
            _healthHandler = null;
        }

        try
        {
            renderer.Detach();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "渲染器 Detach 失败（继续释放）。");
        }

        try
        {
            renderer.Dispose();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "渲染器 Dispose 失败（已忽略）。");
        }

        _renderer = null;
        _activeFactoryType = null;
        UpdateVideoSinkSubscription();
    }

    /// <summary>渲染器偏好变化：仅在已有渲染器时才重建（未就绪时下次 Attach 自然生效）。</summary>
    private void OnRendererTypeChanged()
    {
        if (_renderer is null)
            return;

        DetachRenderer();
        EnsurePresenter();
    }

    /// <summary>适配方式变化：交给渲染器自行处理（渲染器持有宿主表面，能读到最新值）。</summary>
    /// <param name="mode">新的适配方式。</param>
    private void OnAspectRatioChanged(AspectRatioMode mode)
    {
        _ = mode;
        // 目标矩形由渲染器在每次 Present 时按 IMauiRenderSurface.AspectRatio 现算，
        // 因此这里只需触发一次重绘让新比例立即生效。
        _platformSurface?.RequestRedraw();
    }
}
