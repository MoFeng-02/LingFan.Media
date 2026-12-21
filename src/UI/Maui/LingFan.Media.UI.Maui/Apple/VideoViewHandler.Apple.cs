namespace LingFan.Media.UI.Maui;

// VideoViewHandler 的 Apple 分片（iOS 与 Mac Catalyst 共用，仅在这两个 TFM 编入）。
// 命名空间必须与 Handlers/VideoViewHandler.cs 一致——partial 类型不能跨命名空间合并。
/// <summary>
/// <see cref="VideoViewHandler"/> 的 Apple 分片：创建 <c>CAMetalLayer</c> 平台视图并在断开时释放宿主表面。
/// </summary>
public sealed partial class VideoViewHandler
{
    private partial MauiVideoPlatformView CreatePlatformViewCore()
    {
        var logger = VirtualView.Services?.GetService<ILogger<VideoViewHandler>>();
        return new MauiVideoPlatformView(logger);
    }

    private partial void ReleasePlatformResources(MauiVideoPlatformView platformView)
        => platformView.ReleaseResources();
}
