using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 创建 <see cref="AwAuiWindowsVideoRenderer"/> 的工厂。
/// </summary>
/// <remarks>
/// <para>每次 <see cref="Create"/> 返回独立实例：播放器建管线时取一个作为默认渲染器占位，
/// <see cref="VideoView"/> 另取一个绑定到自己的视口并接收 <see cref="IMediaPlayer.VideoFrameAvailable"/> 的帧。</para>
/// <para>工厂持有共享的 <see cref="IGpuDeviceContext"/> 引用；D3D11 设备本身由 <c>AddD3D11Renderer()</c> 的工厂管理，本类不释放。</para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class AwAuiWindowsVideoRendererFactory : IVideoRendererFactory
{
    private readonly IGpuDeviceContext? _gpuContext;
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 初始化 <see cref="AwAuiWindowsVideoRendererFactory"/> 的新实例。
    /// </summary>
    /// <param name="gpuContext">D3D11 共享设备上下文；为 null 时渲染器只能处理软件帧或回读回退。</param>
    /// <param name="loggerFactory">日志工厂。</param>
    /// <exception cref="ArgumentNullException"><paramref name="loggerFactory"/> 为 null。</exception>
    public AwAuiWindowsVideoRendererFactory(IGpuDeviceContext? gpuContext, ILoggerFactory loggerFactory)
    {
        _gpuContext = gpuContext;
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    /// <inheritdoc/>
    public IVideoRenderer Create()
    {
        return new AwAuiWindowsVideoRenderer(
            _gpuContext, _loggerFactory.CreateLogger<AwAuiWindowsVideoRenderer>());
    }
}
