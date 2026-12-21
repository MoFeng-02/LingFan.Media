using System.Runtime.Versioning;
using LingFan.Media.Abstractions;
using Microsoft.Extensions.Logging;

namespace LingFan.Media.UI.AwAUI;

/// <summary>
/// 创建 <see cref="AwAuiAndroidVideoRenderer"/> 的工厂。
/// </summary>
/// <remarks>
/// <para>每次 <see cref="Create"/> 返回独立实例：播放器建管线时取一个作为默认渲染器占位，
/// <see cref="VideoView"/> 另取一个绑定到自己的视口并接收 <see cref="IMediaPlayer.VideoFrameAvailable"/> 的帧。</para>
/// <para>Android 渲染器不依赖宿主注入的 GPU 设备上下文，互操作能力由 AwAUI 视口就绪时提供。</para>
/// </remarks>
[SupportedOSPlatform("android")]
public sealed class AwAuiAndroidVideoRendererFactory : IVideoRendererFactory
{
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 初始化 <see cref="AwAuiAndroidVideoRendererFactory"/> 的新实例。
    /// </summary>
    /// <param name="loggerFactory">日志工厂。</param>
    /// <exception cref="ArgumentNullException"><paramref name="loggerFactory"/> 为 null。</exception>
    public AwAuiAndroidVideoRendererFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
    }

    /// <inheritdoc/>
    public IVideoRenderer Create()
    {
        return new AwAuiAndroidVideoRenderer(
            _loggerFactory.CreateLogger<AwAuiAndroidVideoRenderer>());
    }
}
