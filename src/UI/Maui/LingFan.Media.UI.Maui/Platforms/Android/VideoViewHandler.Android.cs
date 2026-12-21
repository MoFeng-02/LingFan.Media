namespace LingFan.Media.UI.Maui;

/// <summary>
/// <see cref="VideoViewHandler"/> 的 Android 分片：创建 TextureView 平台视图、释放原生窗口。
/// </summary>
/// <remarks>
/// <para>命名空间必须是 <c>LingFan.Media.UI.Maui</c>：partial 类型不能跨命名空间合并，
/// 放到 <c>...Maui.Platforms.Android</c> 下会让 handler 缺少 partial 实现（CS8795）。</para>
/// </remarks>
public sealed partial class VideoViewHandler
{
    private partial MauiVideoPlatformView CreatePlatformViewCore()
    {
        var context = MauiContext?.Context
            ?? throw new InvalidOperationException("MAUI 上下文尚未就绪，无法创建 Android 平台视图。");

        var logger = VirtualView.Services?.GetService<ILogger<VideoViewHandler>>();
        return new MauiVideoPlatformView(context, logger);
    }

    private partial void ReleasePlatformResources(MauiVideoPlatformView platformView)
        => platformView.ReleaseDevice();
}
