using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

// SkiaGpuVideoRenderer 的挂接职责段（部分类，按职责拆分，编译期等价）：Attach/Detach 平台源装配。
internal sealed partial class SkiaGpuVideoRenderer
{
    /// <inheritdoc/>
    public void Attach(IRenderTarget target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (target.NativeHandle is not Visual visual)
            throw new NotSupportedException("SkiaGpuVideoRenderer 需要 IRenderTarget.NativeHandle 为 Avalonia Visual。");

        _visual = visual;
        if (visual is Control control)
        {
            _control = control;
            _topLevel = TopLevel.GetTopLevel(control);
            _controlSize = new Vector(control.Bounds.Width, control.Bounds.Height);
            _stretch = control.GetValue(VideoView.StretchProperty);
            _stretchSubscription = control.GetObservable(VideoView.StretchProperty)
                .Subscribe(new StretchObserver(this));
        }

        // 共享表面源能力快照（IsAvailable 轻量判定）；运行期按此列表做源级回退，
        // 骨架不含句柄类型分支——描述符与呈现适配器的兼容性由 IHostSurfacePresenter 匹配。
        _availableFactories = _surfaceFactories.Where(f => f.IsAvailable).ToList();
        if (_availableFactories.Count == 0)
            throw new NotSupportedException(
                "当前环境无可用共享表面源工厂（须由 GPU 胶水/渲染器工程注册 ISharedGpuSurfaceSourceFactory），Skia GPU 直绘不可用。");

        while (_triedCount < _availableFactories.Count && _source is null)
        {
            var factory = _availableFactories[_triedCount];
            _triedCount++;
            try
            {
                _source = factory.Create();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "共享表面源工厂（{Factory}）Create 失败，尝试下一个。",
                    factory.GetType().Name);
            }
        }
        if (_source is null)
            throw new NotSupportedException(
                "全部共享表面源工厂创建失败，Skia GPU 直绘不可用。");

        _logger.LogInformation("[SKIA-GPU] SkiaGpuVideoRenderer 挂载成功，源={Source}（{Done}/{Total}）。",
            _source.GetType().Name, _triedCount, _availableFactories.Count);

        // CompositionCustomVisual 上屏路径在 Android 禁用：EGL/Vulkan 后端下
        // SendHandlerMessage 消息不达 handler、OnAnimationFrameUpdate 不回调、合成器不渲染该 visual，
        // 且该路径会顶掉 DrawOp 上屏路径导致黑屏。
        const bool EnableCompositionCustomVisual = false;
        if (EnableCompositionCustomVisual && OperatingSystem.IsAndroid())
            AttachCompositionCustomVisual(visual);
    }
}
