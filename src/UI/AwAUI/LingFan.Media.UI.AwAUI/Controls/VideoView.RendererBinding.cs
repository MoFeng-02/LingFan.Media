using LingFan.Media.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

// VideoView 的渲染器解析与帧投递段：按后注册优先建回退链、维护播放器帧订阅、转发 Present。
public sealed partial class VideoView
{
    private bool EnsureRenderer()
    {
        if (Volatile.Read(ref _renderer) is not null)
            return false;

        List<IVideoRendererFactory> factories;
        try
        {
            factories = [.. _services.GetServices<IVideoRendererFactory>()];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AwAUI 视频视图解析 IVideoRendererFactory 失败，视频不会上屏。");
            return false;
        }

        // 后注册优先：AddAwAuiVideoRenderer() 应在其它视频渲染器工厂之后调用。
        for (int i = factories.Count - 1; i >= 0; i--)
        {
            IVideoRendererFactory factory = factories[i];
            IVideoRenderer? candidate = null;
            try
            {
                candidate = factory.Create();
                if (candidate is not IAwAuiVideoRenderer renderer)
                {
                    // 其它工厂的实例可能由其工厂共享（例如缓存单例），不归本控件释放。
                    _logger.LogDebug(
                        "AwAUI 视频视图跳过非 AwAUI 渲染器工厂 {Factory}。", factory.GetType().Name);
                    continue;
                }

                renderer.Attach(this);
                bool installed;
                lock (_gate)
                {
                    installed = _renderer is null;
                    if (installed)
                        _renderer = renderer;
                }

                if (!installed)
                {
                    // 其它路径已经装入渲染器，释放本次多余的附加实例。
                    ReleaseRenderer(renderer);
                    UpdateSubscription();
                    return true;
                }

                _logger.LogInformation(
                    "AwAUI 视频视图已附加渲染器 {Renderer}（{Factory}）。",
                    renderer.GetType().Name, factory.GetType().Name);
                UpdateSubscription();
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "AwAUI 视频渲染器工厂 {Factory} 创建或附加失败，回退到下一个工厂。",
                    factory.GetType().Name);
                if (candidate is IAwAuiVideoRenderer failed)
                    ReleaseRenderer(failed);
            }
        }

        _logger.LogError(
            "AwAUI 视频视图没有可用的 IAwAuiVideoRenderer：请调用 AddLingFanMedia().AddAwAuiVideoRenderer()" +
            "（Windows 硬解路径还需先调用 AddD3D11Renderer()）。");
        return false;
    }

    private void ReleaseRenderer(IAwAuiVideoRenderer? renderer)
    {
        if (renderer is null)
            return;

        try
        {
            renderer.Detach();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AwAUI 视频渲染器 Detach 失败（继续释放）。");
        }

        try
        {
            renderer.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AwAUI 视频渲染器 Dispose 失败。");
        }
    }

    private void UpdateSubscription()
    {
        lock (_gate)
        {
            UnsubscribeLocked();
            SubscribeLocked();
        }
    }

    private void SubscribeLocked()
    {
        if (_subscribed || !_mounted || _player is null || _renderer is null)
            return;

        _player.VideoFrameAvailable += PresentFrame;
        _subscribed = true;
    }

    private void UnsubscribeLocked()
    {
        if (!_subscribed)
            return;

        if (_player is not null)
            _player.VideoFrameAvailable -= PresentFrame;
        _subscribed = false;
    }

    private void PresentFrame(VideoFrame frame)
    {
        IAwAuiVideoRenderer? renderer = Volatile.Read(ref _renderer);
        if (renderer is null)
            return;

        try
        {
            renderer.Present(frame);
        }
        catch (ObjectDisposedException)
        {
            // 视图正在卸载并释放渲染器，在途的帧直接丢弃。
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AwAUI 视频渲染器 Present 抛出异常（本帧丢弃）。");
        }
    }
}
