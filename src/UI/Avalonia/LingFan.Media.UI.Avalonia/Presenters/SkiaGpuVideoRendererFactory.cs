using System;
using Avalonia.Media;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.Avalonia;

/// <summary>
/// <see cref="SkiaGpuVideoRenderer"/> 的工厂（同 device Skia GPU 直绘）。
/// </summary>
/// <remarks>
/// <para>类名含 <c>SkiaGpuVideoRenderer</c> 以支持 <c>VideoView.RendererType</c> 前置匹配。
/// 回退链位置：在 Composition 渲染器之后、CPU Skia 之前——Android 上 Composition 因
/// <see cref="SharedGpuHandleKind.VulkanNativeImage"/> 不被合成器支持而让位，本工厂接手直绘；
/// Windows/Linux/Apple 上无 VulkanNativeImage 源，Attach 抛 <see cref="NotSupportedException"/>
/// 自动跳过，既有 Composition 路径不受影响。</para>
/// <para><b>AOT 兼容</b>：sealed 类，构造函数自动解析，无反射。</para>
/// </remarks>
public sealed class SkiaGpuVideoRendererFactory : IVideoRendererFactory
{
    private readonly IEnumerable<ISharedGpuSurfaceSourceFactory> _surfaceFactories;
    private readonly IEnumerable<IHostSurfacePresenter> _hostPresenters;
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 初始化 <see cref="SkiaGpuVideoRendererFactory"/> 的新实例。
    /// </summary>
    /// <param name="surfaceFactories">共享表面源工厂集合（DI 注入）。</param>
    /// <param name="hostPresenters">宿主表面呈现适配器集合（DI 注入，能力自报选择）。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    public SkiaGpuVideoRendererFactory(
        IEnumerable<ISharedGpuSurfaceSourceFactory> surfaceFactories,
        IEnumerable<IHostSurfacePresenter> hostPresenters,
        ILoggerFactory loggerFactory)
    {
        _surfaceFactories = surfaceFactories ?? throw new ArgumentNullException(nameof(surfaceFactories));
        _hostPresenters = hostPresenters ?? throw new ArgumentNullException(nameof(hostPresenters));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }


    /// <inheritdoc/>
    public IVideoRenderer Create()
        => new SkiaGpuVideoRenderer(_surfaceFactories, _hostPresenters, _loggerFactory.CreateLogger<SkiaGpuVideoRenderer>());
}
